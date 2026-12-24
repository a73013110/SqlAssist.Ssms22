using System.Text;

namespace SqlAssist.Core.Sampling;

/// <summary>
/// 一個值長什麼樣子：數字、英文、中文各收成一個代號，標點照留。
/// </summary>
/// <remarks>
/// 判斷「這一格像不像這一欄平常的樣子」用的，不判斷對錯：<c>LN-0042</c> 與 <c>LN-17</c> 是同一個
/// 樣子 <c>a-9</c>，<c>N/A</c> 是 <c>a/a</c>。連續的同一類收成一個，長度不同的編號才不會各算各的。
/// </remarks>
public static class SqlValueShape
{
    /// <summary>樣子只取前面這麼多段；一段話的樣子本來就每一列都不同，再長也分不出更多。</summary>
    private const int MaximumLength = 24;

    /// <summary>值的樣子；null 與只有空白的值回空字串，代表這一格沒有東西。</summary>
    public static string Of(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var shape = new StringBuilder(MaximumLength);
        var last = '\0';

        foreach (var character in text!)
        {
            var kind = KindOf(character);
            if (kind == last) continue;

            shape.Append(kind);
            last = kind;
            if (shape.Length == MaximumLength) break;
        }

        return shape.ToString();
    }

    private static char KindOf(char character)
    {
        if (char.IsDigit(character)) return '9';
        if (char.IsWhiteSpace(character)) return ' ';
        if (!char.IsLetter(character)) return character;

        // 上面的分支已經把字母都收成 a，w 不會與原文的字撞在一起。
        return character < '\u2E80' ? 'a' : 'w';
    }
}
