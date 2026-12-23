using System;
using System.Collections.Generic;

namespace SqlAssist.Core.Parsing;

/// <summary>
/// 找出文字中某個位置所在的識別字，供滑鼠停留提示與物件解析使用。
/// </summary>
/// <remarks>
/// 看的是詞元而不是字元：<c>'[' + @name + ']'</c> 的兩個括號各在一個字串裡，逐字元找括號會把中間整段讀成
/// 一個叫 <c>' + @name + '</c> 的名稱，組動態 SQL 的指令碼裡停在變數上就什麼都查不到。
/// </remarks>
public static class SqlIdentifierScanner
{
    /// <summary><see cref="FindAt(SqlScriptTokens, int)"/>，文字只問這一次時用。</summary>
    public static SqlIdentifierReference? FindAt(string text, int position) => FindAt(new SqlScriptTokens(text), position);

    /// <summary>
    /// 取得 <paramref name="position"/> 所在的識別字，連同它左邊的限定字；該位置不在識別字上、
    /// 或位於字串與註解之中時回傳 null。
    /// </summary>
    /// <remarks>緊貼在識別字右側也算在它上面：打完一個名稱的游標就停在那裡。</remarks>
    public static SqlIdentifierReference? FindAt(SqlScriptTokens script, int position)
    {
        if (script is null)
        {
            throw new ArgumentNullException(nameof(script));
        }

        return FindSegmentAt(script, position) is var segment && segment >= 0 ? ReadReference(script, segment) : null;
    }

    /// <summary>
    /// 取得 <paramref name="position"/> 指著的那個名稱：限定字那一段若是別名，只到那一段為止；
    /// 否則是整串多段式名稱。
    /// </summary>
    /// <param name="namesColumnOwner">
    /// 名稱第一段（只有一段的參考）是不是指著某個資料來源、後面接的是它的欄位：
    /// <c>l.CopyNo</c> 的 <c>l</c> 是，<c>dbo.Loan</c> 的 <c>dbo</c> 不是。只有停在一串名稱的
    /// 第一段、而且後面還有別段時才會問——那是唯一要看範圍才分得出來的情形。
    /// </param>
    /// <remarks>
    /// <see cref="FindAt(SqlScriptTokens, int)"/> 只往左讀限定字，停在 <c>dbo</c> 上得到的是 <c>dbo</c>
    /// 這一段。那不是使用者指的東西：結構描述、資料庫與連結伺服器那幾段都只是在說後面
    /// 那個物件在哪裡，停在哪一段指的都是同一個物件。例外只有別名——<c>l.CopyNo</c> 停在
    /// <c>l</c> 上問的是那張表，停在 <c>CopyNo</c> 上問的是那個欄位，兩段各是一個答案。
    /// 中間那幾段（前面已經有限定字）不可能是別名：別名只有一段。
    /// </remarks>
    public static SqlIdentifierReference? FindNameAt(
        SqlScriptTokens script,
        int position,
        Func<SqlIdentifierReference, bool> namesColumnOwner)
    {
        if (script is null)
        {
            throw new ArgumentNullException(nameof(script));
        }

        if (namesColumnOwner is null)
        {
            throw new ArgumentNullException(nameof(namesColumnOwner));
        }

        var segment = FindSegmentAt(script, position);

        if (segment < 0)
        {
            return null;
        }

        var reference = ReadReference(script, segment);
        var last = FindLastSegment(script, segment);

        return last == segment || (reference.Path is { QualifierSlotCount: 0 } && namesColumnOwner(reference))
            ? reference
            : ReadReference(script, last);
    }

    /// <summary><paramref name="position"/> 所在的識別字詞元；不在識別字上時是 -1。</summary>
    private static int FindSegmentAt(SqlScriptTokens script, int position)
    {
        if (position < 0 || position > script.Text.Length)
        {
            return -1;
        }

        var tokens = script.All;
        var index = SqlTokenNavigator.CountStartingBefore(tokens, position + 1) - 1;

        // 右邊緊接著別的東西（Loan|)、Loan|.CopyNo）時，起點在位置上的是那個符號，識別字是前一個。
        if (index >= 1 && tokens[index].Start == position && !IsSegment(script.Text, tokens[index]))
        {
            index--;
        }

        return index >= 0 && position <= tokens[index].End && IsSegment(script.Text, tokens[index]) ? index : -1;
    }

    /// <summary>
    /// 從 <paramref name="segment"/> 一路往左讀限定字。
    /// </summary>
    /// <remarks>
    /// 不是只吃一段：只吃一段的話 <c>[192.0.2.10].[LibArchive].[dbo].[Loan]</c> 會被讀成 <c>dbo.Loan</c>，
    /// 而 F12 會跳到目前連線裡同名的那一個物件——跳錯地方比跳不動糟。
    ///
    /// 讀到上限之後還有下一段，代表這個名稱段數過多。那時不留下路徑，
    /// 讓下游明確地查不到，而不是拿最後四段去猜。
    /// </remarks>
    private static SqlIdentifierReference ReadReference(SqlScriptTokens script, int segment)
    {
        var tokens = script.All;
        var name = tokens[segment].Value;
        var parts = new List<string> { name };
        var start = tokens[segment].Start;
        var dot = segment - 1;

        while (parts.Count <= SqlObjectPath.MaximumNameParts &&
               dot >= 1 &&
               tokens[dot].IsPunctuation(".") &&
               OnSameLine(script.Text, tokens[dot - 1].End, start))
        {
            var previous = tokens[dot - 1];

            // 又一個點號，代表中間這一段省略了：LibArchive..Loan 少寫結構描述。
            // 補一個零長度的段，右對齊時位置才對得回去。
            if (previous.IsPunctuation("."))
            {
                parts.Insert(0, string.Empty);
                start = previous.End;
                dot--;
                continue;
            }

            if (!IsSegment(script.Text, previous, followedBy: tokens[dot]))
            {
                break;
            }

            parts.Insert(0, previous.Value);
            start = previous.Start;
            dot -= 2;
        }

        SqlObjectPath.TryParseName(parts, out var path);
        return new SqlIdentifierReference(name, path, start, tokens[segment].End - start);
    }

    /// <summary>從 <paramref name="segment"/> 往右跨過 <c>.段</c>，這個名稱的最後一段；後面沒有別段時是它自己。</summary>
    /// <remarks>
    /// 與 <see cref="ReadReference"/> 同一種寫法的反方向：點號兩側可以有空白，
    /// <c>LibArchive..Loan</c> 少寫的那一段直接跨過，名稱不跨行。
    /// </remarks>
    private static int FindLastSegment(SqlScriptTokens script, int segment)
    {
        var tokens = script.All;
        var last = segment;

        while (true)
        {
            var next = last + 1;

            while (next < tokens.Count && tokens[next].IsPunctuation("."))
            {
                next++;
            }

            if (next == last + 1 ||
                next >= tokens.Count ||
                !IsSegment(script.Text, tokens[next], follows: tokens[next - 1]) ||
                !OnSameLine(script.Text, tokens[last].End, tokens[next].Start))
            {
                return last;
            }

            last = next;
        }
    }

    /// <summary>寫得進名稱的一段：變數（<c>@x.value</c>），或同一行寫完、至少一個字元的識別字。</summary>
    private static bool IsSegment(string text, SqlToken token) =>
        token.Value.Length > 0 &&
        token.Kind is SqlTokenKind.Identifier or SqlTokenKind.Variable &&
        (!token.IsQuoted || OnSameLine(text, token.Start, token.End));

    /// <summary>
    /// 與點號相連的一段。隔著空白的關鍵字屬於旁邊的子句：<c>SELECT l. FROM</c> 的 FROM 不是欄位；緊貼著的是名稱。
    /// </summary>
    private static bool IsSegment(string text, SqlToken token, SqlToken? followedBy = null, SqlToken? follows = null) =>
        IsSegment(text, token) &&
        (token.Kind == SqlTokenKind.Variable ||
            SqlTokenNavigator.IsNamePart(token) ||
            token.End == followedBy?.Start ||
            token.Start == follows?.End);

    private static bool OnSameLine(string text, int start, int end)
    {
        for (var index = start; index < end; index++)
        {
            if (text[index] is '\n' or '\r')
            {
                return false;
            }
        }

        return true;
    }
}
