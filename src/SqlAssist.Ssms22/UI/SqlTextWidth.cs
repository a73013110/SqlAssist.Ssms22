using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using SqlAssist.Core.Scripting;

namespace SqlAssist.Ssms22.UI;

/// <summary>
/// 一行文字大約多寬：逐字累加，同一個字只量一次。
/// </summary>
/// <remarks>
/// 欄寬要看過整批資料才定得下來，兩百列乘一百多欄就是幾萬格；每一格都排一次版要好幾百毫秒，
/// 查表相加只要幾毫秒。不計字距調整，差距比一格的內距小。
/// </remarks>
internal sealed class SqlTextWidth
{
    /// <summary>以這個字級量，再照比例換算；字級太小時捨入誤差會累積。</summary>
    private const double MeasuredSize = 100;

    private readonly Typeface _typeface;
    private readonly Dictionary<char, double> _advances = new();

    public SqlTextWidth(FontFamily font) =>
        _typeface = new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    /// <param name="limit">到這麼寬就停；長文字不必加到最後一個字。</param>
    public double Measure(string text, double fontSize, double limit = double.PositiveInfinity)
    {
        var width = 0d;

        foreach (var character in text)
        {
            width += Advance(character) * fontSize;
            if (width >= limit) return limit;
        }

        return width;
    }

    private double Advance(char character)
    {
        // 中日韓文字與全形符號都是一個字寬，不必為每一個漢字各量一次；成對的 surrogate 從寬估。
        if (character >= '\u2E80') return 1;
        if (_advances.TryGetValue(character, out var advance)) return advance;

        // 換行在格子裡畫成記號，比空白寬；照空白算的話，剛好放得下的字會變成省略號。
        var glyph = character == '\n' ? LineBreaks.Mark.ToString() : char.IsControl(character) ? " " : character.ToString();
        advance = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            _typeface, MeasuredSize, Brushes.Black, pixelsPerDip: 1).WidthIncludingTrailingWhitespace / MeasuredSize;
        _advances.Add(character, advance);
        return advance;
    }
}
