using System.Collections.Generic;

namespace SqlAssist.Core.Parsing;

/// <summary>ODBC 跳脫序列：<c>{fn NOW()}</c>、<c>{d '2026-01-01'}</c>、<c>{ts '…'}</c>。</summary>
/// <remarks>
/// 大括號在 T-SQL 裡還有另一種意思：圖形查詢的重複次數（<c>SHORTEST_PATH((a-(b)-&gt;){1,3} …)</c>）。
/// 分得開它們的是左大括號後面那個字，各處自己認大括號的症狀是重複次數被當成寫完的運算元，
/// 之後列不出 <c>LAST_NODE</c> 與別名。
/// </remarks>
internal static class SqlOdbcEscape
{
    /// <summary><paramref name="index"/> 是 <c>{fn</c> 的 <c>fn</c>，後面寫的是 ODBC 純量函式。</summary>
    public static bool OpensFunction(IReadOnlyList<SqlToken> tokens, int index) =>
        index >= 1 && tokens[index].IsKeyword("fn") && IsBrace(tokens[index - 1], "{");

    /// <summary><paramref name="name"/> 是 <c>{fn</c> 裡呼叫的函式名稱。</summary>
    public static bool CallsFunction(IReadOnlyList<SqlToken> tokens, int name) => OpensFunction(tokens, name - 1);

    /// <summary><paramref name="index"/> 的右大括號關上一段跳脫序列，也就是寫完一個運算元；重複次數的不算。</summary>
    public static bool Closes(IReadOnlyList<SqlToken> tokens, int index) => FindOpening(tokens, index) >= 0;

    /// <summary>右大括號 <paramref name="close"/> 關上的跳脫序列從哪個左大括號開始；不是跳脫序列時為 -1。</summary>
    public static int FindOpening(IReadOnlyList<SqlToken> tokens, int close)
    {
        if (!IsBrace(tokens[close], "}"))
        {
            return -1;
        }

        var depth = 0;

        for (var open = close; open >= 0; open--)
        {
            if (IsBrace(tokens[open], "}"))
            {
                depth++;
            }
            else if (IsBrace(tokens[open], "{") && --depth == 0)
            {
                return tokens[open + 1] is { Kind: SqlTokenKind.Identifier, IsQuoted: false } ? open : -1;
            }
        }

        return -1;
    }

    private static bool IsBrace(SqlToken token, string brace) =>
        token.Kind == SqlTokenKind.Operator && token.Value == brace;
}
