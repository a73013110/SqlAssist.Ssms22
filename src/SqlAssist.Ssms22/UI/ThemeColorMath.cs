using System;
using System.Windows.Media;

namespace SqlAssist.Ssms22.UI;

internal static class ThemeColorMath
{
    /// <summary>圖形至少 3:1；向黑或白漸進調整，保留種類色相且不假設編輯器與殼層同色。</summary>
    public static Color EnsureGraphicContrast(Color candidate, Color background)
        => EnsureMinimumContrast(candidate, background, 3);

    public static Color EnsureTextContrast(Color candidate, Color background)
        => EnsureMinimumContrast(candidate, background, 4.5);

    /// <summary>固定使用者字色，優先同時滿足文字與外部底色對比；無法兼得時以文字可讀為先。</summary>
    public static Color EnsureBackgroundForText(Color candidate, Color foreground, Color editorBackground)
    {
        candidate = Composite(candidate, editorBackground);
        Color? readable = null;
        // 有界搜尋只發生在配色變更，不進入游標、捲動或 GetTags 路徑。
        for (var step = 0; step <= 20; step++)
        {
            for (var direction = 0; direction < 2; direction++)
            {
                var channel = direction == 0 ? (byte)0 : (byte)255;
                var adjusted = Composite(Color.FromArgb((byte)Math.Round(255 * step / 20.0), channel, channel, channel), candidate);
                if (Contrast(foreground, adjusted) < 4.5) continue;
                readable ??= adjusted;
                if (Contrast(adjusted, editorBackground) >= 3) return adjusted;
            }
        }
        // 某些指定字色無法同時滿足兩個表面；不可為了背景辨識度把自訂白字改成黑字。
        return readable ?? (Contrast(foreground, Colors.Black) >= Contrast(foreground, Colors.White) ? Colors.Black : Colors.White);
    }

    private static Color EnsureMinimumContrast(Color candidate, Color background, double minimum)
    {
        candidate = Composite(candidate, background);
        var target = Contrast(Colors.Black, background) >= Contrast(Colors.White, background) ? Colors.Black : Colors.White;
        for (var step = 0; step <= 20; step++)
        {
            var color = Composite(Color.FromArgb((byte)Math.Round(255 * step / 20.0), target.R, target.G, target.B), candidate);
            if (Contrast(color, background) >= minimum) return color;
        }
        return target;
    }

    public static Color EnsureContrast(Color candidate, Color background, Color fallback)
    {
        return Contrast(candidate, background) >= 4.5 ? candidate : fallback;
    }

    public static double Contrast(Color foreground, Color background)
    {
        var first = Luminance(Composite(foreground, background));
        var second = Luminance(background);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    public static Color Composite(Color foreground, Color background)
    {
        var alpha = foreground.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Round(foreground.R * alpha + background.R * (1 - alpha)),
            (byte)Math.Round(foreground.G * alpha + background.G * (1 - alpha)),
            (byte)Math.Round(foreground.B * alpha + background.B * (1 - alpha)));
    }

    /// <summary>WCAG 相對亮度；狀態底色要落在哪一條亮度帶由它判定。</summary>
    public static double Luminance(Color color) =>
        0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

    private static double Linear(byte value)
    {
        var channel = value / 255.0;
        return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
    }
}
