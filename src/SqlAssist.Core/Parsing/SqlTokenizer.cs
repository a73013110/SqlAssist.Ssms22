using System;
using System.Collections.Generic;
using System.Text;

namespace SqlAssist.Core.Parsing;

/// <summary>
/// T-SQL 詞法分析器。
/// </summary>
/// <remarks>
/// 只做詞法、不建語法樹。編輯中的敘述幾乎總是不完整，語法樹在這種輸入上不是失敗
/// 就是要靠錯誤復原猜測；詞法串流則永遠可得，而別名解析所需的資訊
/// （FROM／JOIN 之後的名稱與別名）在詞法層就足夠。
///
/// 空白與註解不會出現在輸出中，但每個詞法單元都帶原始位置，
/// 因此仍可對應回編輯器的位移。
/// </remarks>
public static partial class SqlTokenizer
{
    /// <summary>
    /// 預估容量用的「每個詞元幾個字元」，含空白。
    /// </summary>
    /// <remarks>
    /// 寧可估多：縮排深的指令碼五、六個字元一個詞元，密的不到四個。估多只是尾端空著四分之一，估少會倍增一次，
    /// 幾千行的指令碼一鍵就多配置兩份大型陣列。
    /// </remarks>
    private const int CharactersPerToken = 4;

    /// <summary>將整份文字切成詞法單元，略過空白與註解。</summary>
    public static IReadOnlyList<SqlToken> Tokenize(string sql)
    {
        return Tokenize(sql, 0, sql?.Length ?? 0);
    }

    /// <summary>
    /// 將整份文字切成詞法單元，並保留註解。
    /// </summary>
    /// <remarks>
    /// 供語法著色使用：著色要畫出每一個字元屬於什麼，漏掉註解就會看到
    /// 一整段被當成普通文字。語意分析仍應使用不含註解的多載。
    /// </remarks>
    public static IReadOnlyList<SqlToken> TokenizeWithComments(string sql)
    {
        return Tokenize(sql, 0, sql?.Length ?? 0, includeComments: true);
    }

    /// <summary>只切出 <paramref name="start"/> 到 <paramref name="end"/> 之間的詞法單元。</summary>
    public static IReadOnlyList<SqlToken> Tokenize(string sql, int start, int end)
    {
        return Tokenize(sql, start, end, includeComments: false);
    }

    /// <param name="includeComments">是否把註解也當成詞法單元輸出。</param>
    public static IReadOnlyList<SqlToken> Tokenize(string sql, int start, int end, bool includeComments)
    {
        if (sql is null)
        {
            throw new ArgumentNullException(nameof(sql));
        }

        if (start < 0 || start > sql.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(start));
        }

        if (end < start || end > sql.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(end));
        }

        var tokens = new List<SqlToken>((end - start) / CharactersPerToken + 16);
        Append(tokens, sql, start, end, includeComments);
        return tokens;
    }

    private static void Append(List<SqlToken> tokens, string sql, int start, int end, bool includeComments)
    {
        var index = start;
        var words = new WordPool(sql);

        while (index < end)
        {
            var current = sql[index];

            if (char.IsWhiteSpace(current))
            {
                index++;
                continue;
            }

            if (SqlTrivia.StartsLineComment(sql, index, end))
            {
                var commentEnd = SqlTrivia.SkipLineComment(sql, index, end);

                if (includeComments)
                {
                    tokens.Add(CreateComment(sql, index, commentEnd));
                }

                index = commentEnd;
                continue;
            }

            if (SqlTrivia.StartsBlockComment(sql, index, end))
            {
                var commentEnd = SqlTrivia.SkipBlockComment(sql, index, end);

                if (includeComments)
                {
                    tokens.Add(CreateComment(sql, index, commentEnd));
                }

                index = commentEnd;
                continue;
            }

            if (current == '[')
            {
                tokens.Add(ReadDelimitedIdentifier(sql, index, end, ']', out index));
                continue;
            }

            if (current == '"')
            {
                tokens.Add(ReadDelimitedIdentifier(sql, index, end, '"', out index));
                continue;
            }

            if (current == '\'')
            {
                tokens.Add(ReadString(sql, index, index, end, out index));
                continue;
            }

            // N'...' 是 Unicode 字串，不是名為 N 的識別字。
            if ((current == 'N' || current == 'n') && index + 1 < end && sql[index + 1] == '\'')
            {
                tokens.Add(ReadString(sql, index, index + 1, end, out index));
                continue;
            }

            if (current == '@')
            {
                tokens.Add(ReadVariable(words, sql, index, end, out index));
                continue;
            }

            if (char.IsDigit(current) ||
                (current == '.' && index + 1 < end && char.IsDigit(sql[index + 1])))
            {
                tokens.Add(ReadNumber(sql, index, end, out index));
                continue;
            }

            // $action、$identity、$node_id 是虛擬資料行，一個名稱；$ 接數字是 money 常值，照舊拆開。
            if (IsIdentifierStart(current) ||
                (current == '$' && index + 1 < end && IsIdentifierStart(sql[index + 1])))
            {
                tokens.Add(ReadIdentifier(words, sql, index, end, out index));
                continue;
            }

            tokens.Add(ReadSymbol(sql, index, end, out index));
        }
    }

    private static SqlToken CreateComment(string sql, int start, int end)
    {
        var text = sql.Substring(start, end - start);
        return new SqlToken(SqlTokenKind.Comment, start, end - start, text, text, isQuoted: false);
    }

    /// <summary>讀出方括號或雙引號識別字，並還原重複結束字元的跳脫。</summary>
    private static SqlToken ReadDelimitedIdentifier(string sql, int start, int end, char closing, out int next)
    {
        var builder = new StringBuilder();
        var index = start + 1;
        var terminated = false;

        while (index < end)
        {
            if (sql[index] == closing)
            {
                if (index + 1 < end && sql[index + 1] == closing)
                {
                    builder.Append(closing);
                    index += 2;
                    continue;
                }

                index++;
                terminated = true;
                break;
            }

            builder.Append(sql[index]);
            index++;
        }

        // 未結束的識別字（正在輸入中）仍要回報，讓上層拿得到已輸入的前綴。
        _ = terminated;
        next = index;
        return new SqlToken(
            SqlTokenKind.Identifier,
            start,
            index - start,
            sql.Substring(start, index - start),
            builder.ToString(),
            isQuoted: true);
    }

    private static SqlToken ReadString(string sql, int start, int quoteIndex, int end, out int next)
    {
        var index = quoteIndex + 1;

        while (index < end)
        {
            if (sql[index] == '\'')
            {
                if (index + 1 < end && sql[index + 1] == '\'')
                {
                    index += 2;
                    continue;
                }

                index++;
                break;
            }

            index++;
        }

        next = index;
        var text = sql.Substring(start, index - start);
        return new SqlToken(SqlTokenKind.String, start, index - start, text, text, isQuoted: false);
    }

    private static SqlToken ReadVariable(WordPool words, string sql, int start, int end, out int next)
    {
        var index = start;

        while (index < end && sql[index] == '@')
        {
            index++;
        }

        while (index < end && IsIdentifierPart(sql[index]))
        {
            index++;
        }

        next = index;
        var text = words.Get(start, index - start);
        return new SqlToken(SqlTokenKind.Variable, start, index - start, text, text, isQuoted: false);
    }

    private static SqlToken ReadNumber(string sql, int start, int end, out int next)
    {
        var index = start;

        if (index + 1 < end && sql[index] == '0' && (sql[index + 1] == 'x' || sql[index + 1] == 'X'))
        {
            index += 2;

            while (index < end && Uri.IsHexDigit(sql[index]))
            {
                index++;
            }
        }
        else
        {
            while (index < end && (char.IsDigit(sql[index]) || sql[index] == '.'))
            {
                index++;
            }

            if (index < end && (sql[index] == 'e' || sql[index] == 'E'))
            {
                index++;

                if (index < end && (sql[index] == '+' || sql[index] == '-'))
                {
                    index++;
                }

                while (index < end && char.IsDigit(sql[index]))
                {
                    index++;
                }
            }
        }

        next = index;
        var text = sql.Substring(start, index - start);
        return new SqlToken(SqlTokenKind.Number, start, index - start, text, text, isQuoted: false);
    }

    private static SqlToken ReadIdentifier(WordPool words, string sql, int start, int end, out int next)
    {
        var index = start;

        while (index < end && IsIdentifierPart(sql[index]))
        {
            index++;
        }

        next = index;
        var text = words.Get(start, index - start);
        return new SqlToken(SqlTokenKind.Identifier, start, index - start, text, text, isQuoted: false);
    }

    private static SqlToken ReadSymbol(string sql, int start, int end, out int next)
    {
        // 先比對兩字元運算子，否則 <= 會被拆成 < 與 =。
        if (start + 1 < end && PairSymbol(sql[start], sql[start + 1]) is { } pair)
        {
            next = start + 2;
            var kind = pair == "::" ? SqlTokenKind.Punctuation : SqlTokenKind.Operator;
            return new SqlToken(kind, start, 2, pair, pair, isQuoted: false);
        }

        var single = sql[start] < SingleSymbols.Length ? SingleSymbols[sql[start]] : sql[start].ToString();
        next = start + 1;
        var singleKind = IsPunctuationCharacter(sql[start])
            ? SqlTokenKind.Punctuation
            : SqlTokenKind.Operator;

        return new SqlToken(singleKind, start, 1, single, single, isQuoted: false);
    }

    /// <summary>
    /// 同一次分析裡重複出現的字共用一個字串。
    /// </summary>
    /// <remarks>
    /// 一份指令碼的字絕大多數是重複的：關鍵字、別名、同一張表的欄位。這條路徑在每一次按鍵上，
    /// 各配置一份的代價不在配置本身，而是幾 MB 的短命字串逼出來的回收。每格只留最後一個字，
    /// 撞在同一格就換掉，不必處理容量。池跟著一次分析生滅，不必同步，也不會把整份文字留在記憶體裡。
    /// </remarks>
    private readonly struct WordPool
    {
        private readonly string _sql;
        private readonly string?[] _slots;

        public WordPool(string sql)
        {
            _sql = sql;
            _slots = new string?[512];
        }

        public string Get(int start, int length)
        {
            var hash = length;

            for (var index = start; index < start + length; index++)
            {
                hash = hash * 31 + _sql[index];
            }

            ref var slot = ref _slots[(hash ^ (hash >> 9)) & (_slots.Length - 1)];

            if (slot is null || slot.Length != length || string.CompareOrdinal(slot, 0, _sql, start, length) != 0)
            {
                slot = _sql.Substring(start, length);
            }

            return slot;
        }
    }

    /// <summary>單一符號的文字；一份指令碼有上萬個逗號與括號，各配置一個字串只是給 GC 找事做。</summary>
    private static readonly string[] SingleSymbols = CreateSingleSymbols();

    private static string[] CreateSingleSymbols()
    {
        var symbols = new string[128];

        for (var value = 0; value < symbols.Length; value++)
        {
            symbols[value] = ((char)value).ToString();
        }

        return symbols;
    }

    private static string? PairSymbol(char first, char second) => (first, second) switch
    {
        ('<', '=') => "<=",
        ('>', '=') => ">=",
        ('<', '>') => "<>",
        ('!', '=') => "!=",
        ('!', '<') => "!<",
        ('!', '>') => "!>",
        ('+', '=') => "+=",
        ('-', '=') => "-=",
        ('*', '=') => "*=",
        ('/', '=') => "/=",
        ('%', '=') => "%=",
        ('|', '=') => "|=",
        ('&', '=') => "&=",
        ('^', '=') => "^=",
        (':', ':') => "::",
        _ => null,
    };

    private static bool IsPunctuationCharacter(char value)
    {
        return value == '.' || value == ',' || value == '(' || value == ')' ||
               value == ';' || value == ':';
    }

    /// <summary>
    /// 識別字的第一個字元。
    /// </summary>
    /// <remarks>
    /// <c>#</c> 是暫存表、<c>_</c> 是一般名稱，兩者都可以開頭。
    /// T-SQL 允許 Unicode 字母，因此用 <see cref="char.IsLetter(char)"/> 而非 A-Z 比對，
    /// 中文資料表名稱才不會被切碎。
    /// </remarks>
    private static bool IsIdentifierStart(char value)
    {
        return char.IsLetter(value) || value == '_' || value == '#';
    }

    private static bool IsIdentifierPart(char value)
    {
        return char.IsLetterOrDigit(value) || value == '_' || value == '#' || value == '$';
    }
}
