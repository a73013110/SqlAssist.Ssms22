using System;
using System.Collections.Generic;
using SqlAssist.Core.Keywords;

namespace SqlAssist.Core.Parsing;

/// <summary>
/// 讀出 FROM、JOIN、INTO 這些字後面的<b>一個</b>資料來源：名稱或括號、別名、資料行清單、提示與 PIVOT。
/// </summary>
/// <remarks>
/// 只管一個來源寫到哪裡、叫什麼；哪些字後面接來源、哪些來源屬於游標這一層，
/// 是 <see cref="SqlScopeAnalyzer"/> 的事。資料表定義與資料行的所屬資料表讀的也是同一種東西，
/// 各讀一份的話同一個名稱會解出兩張表。
/// </remarks>
internal static class SqlTableSourceParser
{
    /// <summary>不可能是資料表名稱或別名的關鍵字。</summary>
    private static readonly HashSet<string> ClauseKeywords =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "WHERE", "GROUP", "ORDER", "HAVING", "BY", "JOIN", "INNER", "LEFT",
            "RIGHT", "FULL", "CROSS", "OUTER", "APPLY", "ON", "UNION", "EXCEPT",
            "INTERSECT", "SET", "VALUES", "OPTION", "FOR", "PIVOT", "UNPIVOT",
            "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "WHEN", "THEN",
            "USING", "AND", "OR", "NOT", "TOP", "DISTINCT", "INTO", "EXEC",
            "EXECUTE", "DECLARE", "IF", "WHILE", "BEGIN", "END", "ELSE",
            "RETURN", "OUTPUT", "GO", "AS", "WITH", "TABLESAMPLE", "ASC",
            "DESC", "PERCENT", "TIES", "FROM", "TABLE", "CASE", "ELSE", "NULL"
        };

    /// <summary>別名後面只接資料行清單的資料列集函式。</summary>
    /// <remarks>
    /// 同樣是「名稱加引數清單」的形狀，資料列集函式與衍生資料表一樣後面只有
    /// <c>(column_alias …)</c>，使用者定義的函式卻還寫得出舊式資料表提示，所以這三個
    /// 名字只能寫死。它們是文法的一部分而不是使用者物件，帶結構描述的
    /// <c>dbo.OPENROWSET(…)</c> 因此不在此列。
    ///
    /// <c>OPENXML</c> 不收：它在文法裡自成一條，後面接的是 <c>WITH (結構描述)</c>
    /// 而不是資料行清單。
    /// </remarks>
    private static readonly HashSet<string> RowsetFunctions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "OPENROWSET", "OPENQUERY", "OPENDATASOURCE"
        };

    /// <summary>
    /// 從 <paramref name="index"/> 讀一段 <c>PIVOT (…) 別名</c> 或 <c>UNPIVOT (…) 別名</c>：前一個來源轉出來的新來源。
    /// </summary>
    /// <remarks>
    /// 之後的子句以它的別名引用（<c>PIVOT (…) P CROSS APPLY (SELECT P.[0])</c>），不收的話 <c>P</c> 不是別名，
    /// <c>P.</c> 退回結構描述的解讀。轉出來的資料行要從前一個來源扣掉彙總與 FOR 的資料行、再加上 IN 的值，
    /// 這裡不算：當成解析不出欄位的來源，<c>SELECT *</c> 就不展開，而不是展開成轉之前那張表的欄位。
    /// 前一個來源照樣留著：PIVOT 括號裡的彙總與 FOR 引用的正是它的資料行。
    /// </remarks>
    internal static bool TryParsePivot(
        IReadOnlyList<SqlToken> tokens,
        int index,
        int end,
        out SqlTableReference pivot,
        out int next)
    {
        pivot = null!;
        next = index;

        if (index + 1 >= end ||
            !(tokens[index].IsKeyword("PIVOT") || tokens[index].IsKeyword("UNPIVOT")) ||
            !tokens[index + 1].IsPunctuation("("))
        {
            return false;
        }

        var cursor = SqlTokenNavigator.SkipParenthesised(tokens, index + 1, end);
        var alias = TryReadAlias(tokens, ref cursor, end);

        if (alias is null)
        {
            return false;
        }

        pivot = new SqlTableReference(string.Empty, alias, tokens[index].Start, tokens[cursor - 1].End);
        next = cursor;
        return true;
    }

    /// <summary>從 <paramref name="index"/> 讀一個資料來源：名稱或括號、別名與後面的提示，讀到 <paramref name="end"/> 為止。</summary>
    /// <remarks>
    /// 開放給同組件是因為資料行的所屬資料表（<c>SqlColumnOwner</c>）也要讀同一種東西；
    /// 各讀一份的話，其中一邊多認得一種寫法，同一個名稱就會解出兩張表。
    /// </remarks>
    internal static bool TryParseTableReference(
        IReadOnlyList<SqlToken> tokens,
        int index,
        int end,
        out SqlTableReference reference,
        out int next)
    {
        reference = null!;
        next = index;

        if (index >= end)
        {
            return false;
        }

        var start = index;
        var first = tokens[index];
        SqlObjectPath? path = null;
        var derivedName = string.Empty;
        var isDerived = false;

        // 別名後面那串括號是什麼由來源的形狀決定，見 ReadAliasParentheses。
        var aliasList = AliasList.Hints;

        if (first.IsPunctuation("("))
        {
            // 衍生資料表或資料表值建構式：查不到中繼資料，但別名仍要記下來，
            // 否則後面用這個別名限定欄位時會誤判成資料表名稱。
            index = SqlTokenNavigator.SkipParenthesised(tokens, index, end);
            isDerived = true;
            aliasList = AliasList.Columns;
        }
        else if (first.Kind == SqlTokenKind.Variable)
        {
            derivedName = first.Value;
            isDerived = true;
            index++;

            // xml 變數的方法：FROM @x.nodes('/a') AS T(c)。來源是方法轉出來的資料列而不是變數本身。
            if (index + 2 < end &&
                tokens[index].IsPunctuation(".") &&
                tokens[index + 1].Kind == SqlTokenKind.Identifier &&
                tokens[index + 2].IsPunctuation("("))
            {
                derivedName = tokens[index + 1].Value;
                index = SqlTokenNavigator.SkipParenthesised(tokens, index + 2, end);
                aliasList = AliasList.Columns;
            }
        }
        else if (first.Kind == SqlTokenKind.Identifier && (first.IsQuoted || !ClauseKeywords.Contains(first.Value)))
        {
            var parts = SqlTokenNavigator.ReadNameParts(tokens, ref index, end, ClauseKeywords.Contains);

            if (parts.Count == 0)
            {
                return false;
            }

            // 段數超過上限的名稱查不到，但別名仍要記下來，所以退成衍生來源
            // 而不是整個丟掉：丟掉的話後面用這個別名限定欄位會被誤判成結構描述。
            if (!SqlObjectPath.TryParseName(parts, out path))
            {
                derivedName = parts[parts.Count - 1];
                isDerived = true;
            }

            // 資料表值函式：CROSS APPLY dbo.fn_Split(x) s
            if (index < end && tokens[index].IsPunctuation("("))
            {
                index = SqlTokenNavigator.SkipParenthesised(tokens, index, end);

                // 資料列集函式只接資料行清單；使用者定義的函式兩種都寫得出來。
                aliasList = parts.Count == 1 && !first.IsQuoted && RowsetFunctions.Contains(parts[0])
                    ? AliasList.Columns
                    : AliasList.Either;
            }
        }
        else
        {
            return false;
        }

        // 別名之前與之後都要跳：文法把 TABLESAMPLE 與 WITH (…) 排在別名後面，
        // 而 FROM Loans WITH (NOLOCK) o 這種順序在實際指令碼裡一樣寫得出來。
        SkipTableSourceTail(tokens, ref index, end);

        var alias = TryReadAlias(tokens, ref index, end);
        var columnNames = ReadAliasParentheses(tokens, ref index, end, alias is null ? AliasList.Hints : aliasList);

        SkipTableSourceTail(tokens, ref index, end);

        var referenceStart = tokens[start].Start;
        var referenceEnd = tokens[Math.Max(start, index - 1)].End;

        reference = isDerived || path is null
            ? new SqlTableReference(derivedName, alias, referenceStart, referenceEnd, columnNames)
            : new SqlTableReference(path, alias, referenceStart, referenceEnd, columnNames);

        next = index;
        return true;
    }

    private static string? TryReadAlias(IReadOnlyList<SqlToken> tokens, ref int index, int end)
    {
        var cursor = index;

        if (cursor < end && tokens[cursor].IsKeyword("AS"))
        {
            cursor++;
        }

        if (cursor >= end)
        {
            return null;
        }

        var candidate = tokens[cursor];

        if (candidate.Kind != SqlTokenKind.Identifier)
        {
            return null;
        }

        if (!candidate.IsQuoted && ClauseKeywords.Contains(candidate.Value))
        {
            return null;
        }

        // 下一行的 GOTO 標籤（DELETE FROM dbo.Loan⏎Failure:）不是別名。
        if (cursor + 1 < end && tokens[cursor + 1].IsPunctuation(":"))
        {
            return null;
        }

        index = cursor + 1;
        return candidate.Value;
    }

    /// <summary>
    /// 別名後面那串括號：資料行清單或舊式資料表提示，<b>兩種都要跳完</b>。
    /// </summary>
    /// <remarks>
    /// 「不讀它的內容」與「不跳過它」是兩件事，而只做前者會壞得更難看：剖析停在
    /// 括號前面，後面那個逗號就不再是來源清單的逗號，
    /// <c>FROM dbo.Loan l (NOLOCK), dbo.Copy c</c> 的 <c>dbo.Copy</c> 整個消失。
    /// <c>c.</c> 列不出欄位還算看得出來，<c>SELECT *</c> 展開才是真的糟——它以為只有
    /// 一個來源，攤出一份少了一半欄位、卻仍然執行得動的選取清單。
    ///
    /// 是哪一種先看<b>來源的形狀</b>：衍生資料表與 <see cref="RowsetFunctions"/> 只接資料行
    /// 清單，具名資料表只接提示。使用者定義的函式兩種都寫得出來——
    /// <c>dbo.fn_Loans(0) f (NOLOCK)</c> 是提示，<c>dbo.fn_Split(x) AS s (CopyNo)</c> 是資料行
    /// 清單——只有這一種看括號內容：每一項都以資料表提示開頭才是提示
    /// （<see cref="AllTableHints"/>）。整份當提示的症狀是 <c>s.</c> 列不出 <c>CopyNo</c>；整份當清單則是
    /// <c>SELECT * INTO #Temp FROM dbo.fn(x) f (NOLOCK)</c> 之後，<c>#Temp</c> 的結構只剩一個叫 NOLOCK
    /// 的欄位，假結構一路傳到預覽與 <c>INSERT INTO #Temp</c> 的整句展開。真有資料行叫 NOLOCK 時
    /// 讀成提示，代價只是少列一個名稱。
    ///
    /// 走到這裡不必再分辨資料表提示與函式引數：<c>WITH (NOLOCK)</c> 與函式自己的
    /// 引數清單都在別名<b>之前</b>就跳完了。沒有別名也不收，文法要求這串括號接在
    /// 別名後面。
    ///
    /// 括號還沒關上時當成沒寫，並把位置留在原地：使用者正打到一半，而讀一半的清單
    /// 會覆寫掉主體算得出來的名稱。
    /// </remarks>
    private static IReadOnlyList<string> ReadAliasParentheses(
        IReadOnlyList<SqlToken> tokens,
        ref int index,
        int end,
        AliasList list)
    {
        if (index >= end || !tokens[index].IsPunctuation("("))
        {
            return Array.Empty<string>();
        }

        var close = SqlTokenNavigator.FindClosingParenthesis(tokens, index, end);

        if (close < 0)
        {
            return Array.Empty<string>();
        }

        var isColumnList = list == AliasList.Columns ||
            list == AliasList.Either && !AllTableHints(tokens, index + 1, close);
        var names = isColumnList ? ReadColumnList(tokens, index + 1, close) : Array.Empty<string>();
        index = close + 1;
        return names;
    }

    /// <summary>括號裡逗號隔開的每一項都以資料表提示開頭（<c>NOLOCK</c>、<c>INDEX (ix)</c>）。</summary>
    private static bool AllTableHints(IReadOnlyList<SqlToken> tokens, int start, int end)
    {
        var itemStart = true;

        for (var index = start; index < end; index++)
        {
            var token = tokens[index];

            if (token.IsPunctuation("("))
            {
                index = SqlTokenNavigator.FindClosingParenthesis(tokens, index, end);

                if (index < 0)
                {
                    return false;
                }

                continue;
            }

            if (token.IsPunctuation(","))
            {
                itemStart = true;
                continue;
            }

            if (itemStart && (token.Kind != SqlTokenKind.Identifier || token.IsQuoted || !SqlArgumentCatalog.IsTableHint(token.Value)))
            {
                return false;
            }

            itemStart = false;
        }

        return true;
    }

    /// <summary>別名後面那串括號可能是什麼。</summary>
    private enum AliasList
    {
        /// <summary>舊式資料表提示：具名資料表，或沒寫別名。</summary>
        Hints,

        /// <summary>資料行清單：衍生資料表與資料列集函式。</summary>
        Columns,

        /// <summary>兩種都寫得出來，看內容：使用者定義的資料表值函式。</summary>
        Either,
    }

    /// <summary>
    /// 跳過接在資料來源後面的 <c>TABLESAMPLE</c> 與 <c>WITH (…)</c>。
    /// </summary>
    /// <remarks>
    /// 與 <see cref="ReadAliasParentheses"/> 同一個理由：跳不完的話逗號清單就在這裡
    /// 斷掉。<c>TABLESAMPLE [SYSTEM] (…) [REPEATABLE (…)]</c> 三段都認，因為它們是
    /// 同一個子句拆出來的，少認一段與完全不認的症狀一模一樣。
    ///
    /// 括號配不起來時停在原地，不硬吃到敘述結尾：使用者正打到一半的
    /// <c>WITH (</c> 後面往往就是他要的東西。
    /// </remarks>
    private static void SkipTableSourceTail(IReadOnlyList<SqlToken> tokens, ref int index, int end)
    {
        SkipTableNameSuffix(tokens, ref index, end);

        while (index < end &&
               (tokens[index].IsKeyword("WITH") ||
                   tokens[index].IsKeyword("TABLESAMPLE") ||
                   tokens[index].IsKeyword("REPEATABLE")))
        {
            var open = index + 1;

            if (open < end && tokens[open].IsKeyword("SYSTEM"))
            {
                open++;
            }

            if (open >= end || !tokens[open].IsPunctuation("("))
            {
                return;
            }

            var close = SqlTokenNavigator.FindClosingParenthesis(tokens, open, end);

            if (close < 0)
            {
                return;
            }

            index = close + 1;
        }
    }

    /// <summary>
    /// 跳過資料表名稱的 <c>FOR</c> 後綴：圖形查詢的 <c>FOR PATH</c>，時態表的 <c>FOR SYSTEM_TIME …</c>
    /// （<c>AS OF x</c>、<c>FROM x TO y</c>、<c>BETWEEN x AND y</c>、<c>CONTAINED IN (x, y)</c>、<c>ALL</c>）。
    /// </summary>
    /// <remarks>
    /// 文法把它排在別名前面；跳不過的話 <c>FOR</c> 讀不成別名，<c>JOIN Loan FOR SYSTEM_TIME AS OF @d AS a</c>
    /// 的 <c>a</c> 就不見了，逗號清單也在這裡斷掉，之後的來源全部讀不到。寫到一半時停在讀得到的地方。
    /// </remarks>
    private static void SkipTableNameSuffix(IReadOnlyList<SqlToken> tokens, ref int index, int end)
    {
        if (index + 1 < end && tokens[index].IsKeyword("FOR") && tokens[index + 1].IsKeyword("PATH"))
        {
            index += 2;
            return;
        }

        if (index + 2 >= end || !tokens[index].IsKeyword("FOR") || !tokens[index + 1].IsKeyword("SYSTEM_TIME"))
        {
            return;
        }

        var cursor = index + 2;
        var kind = tokens[cursor];
        cursor++;

        if (kind.IsKeyword("AS") && cursor < end && tokens[cursor].IsKeyword("OF"))
        {
            cursor = SkipOperand(tokens, cursor + 1, end);
        }
        else if ((kind.IsKeyword("FROM") || kind.IsKeyword("BETWEEN")) && (cursor = SkipOperand(tokens, cursor, end)) < end &&
            (tokens[cursor].IsKeyword("TO") || tokens[cursor].IsKeyword("AND")))
        {
            cursor = SkipOperand(tokens, cursor + 1, end);
        }
        else if (kind.IsKeyword("CONTAINED") && cursor < end && tokens[cursor].IsKeyword("IN"))
        {
            cursor = SkipOperand(tokens, cursor + 1, end);
        }
        else if (!kind.IsKeyword("ALL"))
        {
            return;
        }

        index = cursor;
    }

    /// <summary>一個運算元：常值、變數、括號，或函式呼叫。</summary>
    private static int SkipOperand(IReadOnlyList<SqlToken> tokens, int index, int end)
    {
        if (index >= end)
        {
            return index;
        }

        if (!tokens[index].IsPunctuation("("))
        {
            index++;
        }

        return index < end && tokens[index].IsPunctuation("(")
            ? SqlTokenNavigator.SkipParenthesised(tokens, index, end)
            : index;
    }

    /// <summary>讀出一對括號之間的資料行名稱。</summary>
    /// <remarks>
    /// CTE 的 <c>WITH c (a, b)</c> 與資料來源的 <c>AS T (a, b)</c> 是同一串東西，
    /// 因此只有這一份實作；兩處各寫一份的話，其中一邊多認得一種寫法就會對同一段
    /// 文字給出不同的欄位。
    /// </remarks>
    internal static IReadOnlyList<string> ReadColumnList(
        IReadOnlyList<SqlToken> tokens,
        int start,
        int end)
    {
        var names = new List<string>();

        for (var index = start; index < end; index++)
        {
            if (tokens[index].Kind == SqlTokenKind.Identifier)
            {
                names.Add(tokens[index].Value);
            }
        }

        return names;
    }
}
