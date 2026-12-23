using System;
using System.Collections.Generic;
using SqlAssist.Core.Keywords;

namespace SqlAssist.Core.Parsing;

/// <summary>
/// 從指令碼裡讀出由<b>一段查詢</b>定義的名稱：CTE 與 <c>SELECT … INTO #tmp</c>。
/// </summary>
/// <remarks>
/// 只記下名稱與那段查詢在哪裡，資料行要把選取清單遞迴攤平，由 <see cref="SqlColumnSourceResolver"/> 等有人要才算。
/// 帶著資料行定義的寫法在 <see cref="SqlScriptTableCollector"/>。
/// </remarks>
internal static class SqlQueryDeclarationCollector
{
    /// <summary>
    /// 收集指令碼裡所有的 CTE。
    /// </summary>
    /// <remarks>
    /// <c>WITH (NOLOCK)</c> 這類資料表提示自然被排除——它後面接的是左括號
    /// 而不是名稱。
    /// </remarks>
    public static SqlScriptRoster<SqlCommonTableExpression> CommonTableExpressions(IReadOnlyList<SqlToken> tokens)
    {
        var roster = new SqlScriptRoster<SqlCommonTableExpression>.Builder();

        for (var index = 0; index < tokens.Count; index++)
        {
            if (!tokens[index].IsKeyword("WITH"))
            {
                continue;
            }

            var cursor = index + 1;

            while (cursor < tokens.Count)
            {
                var name = tokens[cursor];

                if (name.Kind != SqlTokenKind.Identifier ||
                    (!name.IsQuoted && SqlColumnSourceResolver.SelectListTerminators.Contains(name.Value)))
                {
                    break;
                }

                cursor++;
                var columns = Array.Empty<string>() as IReadOnlyList<string>;

                if (cursor < tokens.Count && tokens[cursor].IsPunctuation("("))
                {
                    var listEnd = SqlTokenNavigator.FindClosingParenthesis(tokens, cursor, tokens.Count);

                    if (listEnd < 0)
                    {
                        break;
                    }

                    columns = SqlTableSourceParser.ReadColumnList(tokens, cursor + 1, listEnd);
                    cursor = listEnd + 1;
                }

                if (cursor + 1 >= tokens.Count ||
                    !tokens[cursor].IsKeyword("AS") ||
                    !tokens[cursor + 1].IsPunctuation("("))
                {
                    break;
                }

                // 還沒關上的主體到文字結尾為止：游標就在裡面，遞迴 CTE 的第二段引用的正是它自己，
                // 丟掉的話 UNION ALL 之後 JOIN 自己的那個名稱一個欄位都列不出來，ON 之後也不列它。
                var bodyEnd = SqlTokenNavigator.FindClosingParenthesis(tokens, cursor + 1, tokens.Count);
                var closed = bodyEnd >= 0;

                if (!closed)
                {
                    bodyEnd = tokens.Count;
                }

                roster.Add(new SqlCommonTableExpression(
                    name.Value,
                    columns,
                    cursor + 2,
                    bodyEnd,
                    name.Start,
                    tokens[closed ? bodyEnd : tokens.Count - 1].End));

                if (!closed)
                {
                    cursor = tokens.Count;
                    break;
                }

                cursor = bodyEnd + 1;

                if (cursor < tokens.Count && tokens[cursor].IsPunctuation(","))
                {
                    cursor++;
                    continue;
                }

                break;
            }

            index = Math.Max(index, cursor - 1);
        }

        return roster.Build();
    }

    /// <summary>
    /// 收集指令碼裡所有 <c>SELECT … INTO #tmp</c> 建立的暫存資料表。
    /// </summary>
    /// <remarks>
    /// 從 <c>SELECT</c> 往前認而不是從 <c>INTO</c> 往回認：<c>INSERT INTO #tmp</c>
    /// 的形狀與這裡一模一樣，往回認會把使用者剛寫的那句 INSERT 讀成一份宣告，
    /// 而那份「宣告」的資料行其實是插入目標的資料行清單。
    ///
    /// 認出一句就整句跳過。巢狀的 <c>SELECT</c>（衍生資料表、CTE 主體、
    /// <c>IN (SELECT …)</c>）寫不出 <c>SELECT … INTO</c>，掃進去只是白費。
    /// </remarks>
    /// <param name="findBoundaries">語句的界線；要替整份指令碼判語句開頭，有 <c>INTO #tmp</c> 才問。</param>
    public static SqlScriptRoster<SqlSelectIntoTable> SelectIntoTables(
        IReadOnlyList<SqlToken> tokens,
        Func<SqlStatementBoundaries> findBoundaries)
    {
        if (!MentionsTemporaryInto(tokens))
        {
            return SqlScriptRoster<SqlSelectIntoTable>.Empty;
        }

        var boundaries = findBoundaries();
        var roster = new SqlScriptRoster<SqlSelectIntoTable>.Builder();

        for (var index = 0; index < tokens.Count; index++)
        {
            if (!tokens[index].IsKeyword("SELECT"))
            {
                continue;
            }

            var end = SqlScopeAnalyzer.FindStatementEnd(boundaries, index);
            var target = FindSelectIntoTarget(tokens, index + 1, end);

            if (target > 0)
            {
                roster.Add(new SqlSelectIntoTable(
                    tokens[target].Value, index, end, tokens[index].Start, tokens[end - 1].End));
            }

            index = Math.Max(index, end - 1);
        }

        return roster.Build();
    }

    /// <summary>
    /// 這句 <c>SELECT</c> 的 <c>INTO</c> 指到的暫存資料表詞法單元；沒有時回傳 -1。
    /// </summary>
    /// <remarks>
    /// 只認深度 0 的 <c>INTO</c>：巢狀查詢裡的那一個屬於它自己。井號開頭則是必要
    /// 條件——<c>SELECT … INTO dbo.NewTable</c> 建的是一張真的資料表，那是中繼資料
    /// 的事，拿這份還沒執行的投影去蓋掉它，等於用「正要變成什麼樣」回答
    /// 「現在長什麼樣」。
    /// </remarks>
    private static int FindSelectIntoTarget(IReadOnlyList<SqlToken> tokens, int start, int end)
    {
        var into = SqlTokenNavigator.FindTopLevel(tokens, start, end, static token => token.IsKeyword("INTO"));

        return into >= 0 && into + 1 < end && tokens[into + 1].IsTemporaryName ? into + 1 : -1;
    }

    /// <summary>整份文字有沒有任何一個 <c>INTO #tmp</c>；沒有就不必替每一句 <c>SELECT</c> 找語句界線。</summary>
    /// <remarks>
    /// 找界線要替整份指令碼判語句開頭，是這份名冊幾乎全部的成本，而多數指令碼一個都沒有。
    /// <c>INSERT INTO #tmp</c> 也算在內：是不是宣告由 <see cref="SelectIntoTables"/> 分，這裡只篩掉不可能的。
    /// </remarks>
    private static bool MentionsTemporaryInto(IReadOnlyList<SqlToken> tokens)
    {
        for (var index = 1; index < tokens.Count; index++)
        {
            if (tokens[index].IsTemporaryName && tokens[index - 1].IsKeyword("INTO")) return true;
        }

        return false;
    }
}
