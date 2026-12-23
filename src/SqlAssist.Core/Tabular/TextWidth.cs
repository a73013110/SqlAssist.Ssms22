using System;

namespace SqlAssist.Core.Tabular;

/// <summary>文字在等寬排版裡佔幾格；欄寬對齊與活頁簿的欄寬估算共用。</summary>
public static class TextWidth
{
    /// <summary>
    /// 最長那一行佔幾格：全形字（中日韓、全形標點）與補充平面的字算 2，其他算 1。
    /// </summary>
    public static int Of(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));

        int widest = 0, current = 0;
        foreach (var c in text)
        {
            if (c == '\n')
            {
                widest = Math.Max(widest, current);
                current = 0;
                continue;
            }

            if (char.IsLowSurrogate(c)) continue;
            current += char.IsHighSurrogate(c) || IsWide(c) ? 2 : 1;
        }

        return Math.Max(widest, current);
    }

    private static bool IsWide(char c) =>
        (c >= 0x1100 && c <= 0x115F) || (c >= 0x2E80 && c <= 0xA4CF) || (c >= 0xAC00 && c <= 0xD7A3) ||
        (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFE30 && c <= 0xFE4F) || (c >= 0xFF00 && c <= 0xFF60) || (c >= 0xFFE0 && c <= 0xFFE6);
}
