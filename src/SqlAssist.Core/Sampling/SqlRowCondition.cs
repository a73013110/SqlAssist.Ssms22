using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAssist.Core.Parsing;

namespace SqlAssist.Core.Sampling;

/// <summary>
/// 使用者在條件列打的那一段：剛好是一個可以接在 <c>WHERE</c> 後面的條件，不多也不少。
/// </summary>
/// <remarks>
/// 這段文字會接進 SQL 本文執行，參數化幫不上忙——它本來就是 SQL。擋得住的唯一辦法是先剖析：
/// 整段必須是<b>單一</b>布林運算式，所以 <c>1 = 1; DELETE …</c>、多一個右括號把外層關掉、
/// 夾帶 <c>ORDER BY</c> 都剖析不過。比對關鍵字做不到這件事：<c>DELETE</c> 可以是欄名，也可以藏在字串裡。
///
/// 剖析得過還是要擋的只有一種：<c>OPENROWSET</c> 這一族，它們的引數是另一段在別處執行的 SQL，
/// 剖析器只看得到一個字串。
/// </remarks>
public sealed class SqlRowCondition
{
    /// <summary>沒有條件。</summary>
    public static readonly SqlRowCondition None = new("", Array.Empty<string>(), isDisjunction: false);

    private readonly bool _isDisjunction;

    private SqlRowCondition(string text, IReadOnlyCollection<string> seekColumns, bool isDisjunction)
    {
        Text = text;
        SeekColumns = seekColumns;
        _isDisjunction = isDisjunction;
    }

    /// <summary>條件原文，頭尾去空白，不含開頭的 <c>WHERE</c>。</summary>
    public string Text { get; }

    public bool IsEmpty => Text.Length == 0;

    /// <summary>
    /// 條件直接拿來跟固定值比的欄位；其中有某個索引的第一欄時，整張表找也不必整張讀。
    /// </summary>
    /// <remarks>
    /// 包在函式裡的欄位、開頭就是萬用字元的 <c>LIKE</c>、排除（<c>&lt;&gt;</c>、<c>NOT</c>）都用不到索引，不列。
    /// <c>OR</c> 只留兩邊都有的：另一邊用不到索引時，整句還是得整張讀。
    /// </remarks>
    public IReadOnlyCollection<string> SeekColumns { get; }

    /// <summary>剖析條件；空白是「沒有條件」，不是錯誤。</summary>
    /// <param name="error">寫法不對時要顯示的那一句；成功時為空字串。</param>
    /// <param name="inQueryWindow">會在查詢視窗自己的連線上執行，看得到那裡的暫存資料表。</param>
    /// <returns>寫法不對時為 null。</returns>
    public static SqlRowCondition? TryParse(string text, out string error, bool inQueryWindow = false)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));

        error = "";
        var body = WithoutWhere(text.Trim());
        if (body.Length == 0) return None;

        var expression = Parse(body, out var errors);

        if (expression is null || errors.Count > 0)
        {
            error = errors.Count > 0 ? ConditionText.Invalid(errors[0].Message) : ConditionText.NotACondition;
            return null;
        }

        var check = new ForbiddenReferences(inQueryWindow);
        expression.Accept(check);

        if (check.Error is { } forbidden)
        {
            error = forbidden;
            return null;
        }

        return new SqlRowCondition(
            body,
            SeekColumnsOf(expression).ToArray(),
            Unwrap(expression) is BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.Or });
    }

    /// <summary>
    /// 接進敘述裡的樣子：自己一對括號，前後都換行。
    /// </summary>
    /// <remarks>換行不是排版：條件可以用 <c>--</c> 結尾，右括號接在同一行會變成註解的一部分。</remarks>
    public string ToPredicate(string newLine) => "(" + newLine + Text + newLine + ")";

    /// <summary>
    /// 在條件列現有的文字後面再加一個條件。
    /// </summary>
    /// <remarks>
    /// 現有的是 <c>A OR B</c> 時先包括號：<c>AND</c> 的優先權比較高，直接接上去查得出結果，只是不對。
    /// 現有的還沒寫對時照樣接上，由執行那一步說哪裡不對，不替使用者丟掉他打的字。
    /// </remarks>
    public static string Append(string text, string addition)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (addition is null) throw new ArgumentNullException(nameof(addition));

        var existing = WithoutWhere(text.Trim());
        if (existing.Length == 0) return addition;

        var separator = EndsWithLineComment(existing) ? "\r\n" : " ";
        return TryParse(existing, out _) is { _isDisjunction: true }
            ? "(" + existing + (separator == " " ? "" : separator) + ") AND " + addition
            : existing + separator + "AND " + addition;
    }

    /// <summary>從查詢視窗複製過來的條件常常帶著 <c>WHERE</c>；收下它，不叫使用者自己刪。</summary>
    private static string WithoutWhere(string text)
    {
        const string keyword = "WHERE";

        return text.Length > keyword.Length &&
               text.StartsWith(keyword, StringComparison.OrdinalIgnoreCase) &&
               (char.IsWhiteSpace(text[keyword.Length]) || text[keyword.Length] is '(' or '[')
            ? text.Substring(keyword.Length).TrimStart()
            : text;
    }

    private static BooleanExpression? Parse(string text, out IList<ParseError> errors)
    {
        using var reader = new StringReader(text);
        return new TSql170Parser(initialQuotedIdentifiers: true).ParseBooleanExpression(reader, out errors);
    }

    private static bool EndsWithLineComment(string text)
    {
        using var reader = new StringReader(text);
        var tokens = new TSql170Parser(initialQuotedIdentifiers: true).GetTokenStream(reader, out _);
        return tokens.LastOrDefault(token => token.TokenType != TSqlTokenType.EndOfFile)?.TokenType ==
               TSqlTokenType.SingleLineComment;
    }

    private static BooleanExpression Unwrap(BooleanExpression expression)
    {
        while (expression is BooleanParenthesisExpression parenthesis) expression = parenthesis.Expression;
        return expression;
    }

    private static HashSet<string> SeekColumnsOf(BooleanExpression expression)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        switch (Unwrap(expression))
        {
            case BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.And } both:
                columns.UnionWith(SeekColumnsOf(both.FirstExpression));
                columns.UnionWith(SeekColumnsOf(both.SecondExpression));
                break;

            case BooleanBinaryExpression either:
                columns.UnionWith(SeekColumnsOf(either.FirstExpression));
                columns.IntersectWith(SeekColumnsOf(either.SecondExpression));
                break;

            case BooleanComparisonExpression comparison when IsSeekable(comparison.ComparisonType):
                AddIfFixed(columns, comparison.FirstExpression, comparison.SecondExpression);
                AddIfFixed(columns, comparison.SecondExpression, comparison.FirstExpression);
                break;

            case BooleanTernaryExpression { TernaryExpressionType: BooleanTernaryExpressionType.Between } between
                when IsFixed(between.ThirdExpression):
                AddIfFixed(columns, between.FirstExpression, between.SecondExpression);
                break;

            case InPredicate { NotDefined: false, Subquery: null } list when list.Values.All(IsFixed):
                AddColumn(columns, list.Expression);
                break;

            case LikePredicate { NotDefined: false, SecondExpression: StringLiteral { Value: { Length: > 0 } pattern } } like
                when pattern[0] is not ('%' or '_' or '['):
                AddColumn(columns, like.FirstExpression);
                break;

            case BooleanIsNullExpression { IsNot: false } isNull:
                AddColumn(columns, isNull.Expression);
                break;
        }

        return columns;
    }

    private static bool IsSeekable(BooleanComparisonType type) => type is
        BooleanComparisonType.Equals or BooleanComparisonType.GreaterThan or BooleanComparisonType.GreaterThanOrEqualTo or
        BooleanComparisonType.LessThan or BooleanComparisonType.LessThanOrEqualTo;

    private static void AddIfFixed(HashSet<string> columns, ScalarExpression column, ScalarExpression value)
    {
        if (IsFixed(value)) AddColumn(columns, column);
    }

    private static void AddColumn(HashSet<string> columns, ScalarExpression expression)
    {
        while (expression is ParenthesisExpression parenthesis) expression = parenthesis.Expression;

        if (expression is ColumnReferenceExpression { MultiPartIdentifier.Identifiers: { Count: > 0 } parts })
        {
            columns.Add(parts[parts.Count - 1].Value);
        }
    }

    /// <summary>這個運算式的值與讀到哪一列無關。</summary>
    private static bool IsFixed(ScalarExpression expression)
    {
        var check = new RowDependency();
        expression.Accept(check);
        return !check.Found;
    }

    private sealed class RowDependency : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(ColumnReferenceExpression node) => Found = true;

        public override void Visit(ScalarSubquery node) => Found = true;
    }

    /// <summary>剖析得過、但在這裡跑不得或一定跑不動的參考；記下第一個。</summary>
    private sealed class ForbiddenReferences : TSqlFragmentVisitor
    {
        private readonly bool _inQueryWindow;

        public ForbiddenReferences(bool inQueryWindow) => _inQueryWindow = inQueryWindow;

        public string? Error { get; private set; }

        public override void Visit(TableReference node)
        {
            switch (node)
            {
                case OpenQueryTableReference:
                case OpenRowsetTableReference:
                case BulkOpenRowset:
                case InternalOpenRowset:
                case OpenRowsetCosmos:
                case AdHocTableReference:
                    Error ??= ConditionText.RemoteSource;
                    break;

                // 另一條連線看不到查詢視窗裡建立的東西；等伺服器回「無效的物件名稱」
                // 只會讓使用者去查一張明明存在的暫存資料表。
                case NamedTableReference { SchemaObject.BaseIdentifier.Value: { } name } when !_inQueryWindow && SqlIdentifier.IsTemporary(name):
                    Error ??= ConditionText.OtherSession(name);
                    break;
            }
        }

        // 變數只活到宣告它的那一批跑完，在哪一條連線上都一樣。
        public override void Visit(VariableReference node) => Error ??= ConditionText.VariableOutOfScope(node.Name);
    }
}
