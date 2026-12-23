using System;

namespace SqlAssist.Core.Preview;

/// <summary>
/// 定位與拖曳共用的數值規則：宿主交來的尺寸可能是 NaN、無限大或負的，先收成算得下去的值。
/// </summary>
/// <remarks>兩個引擎要用同一套：放得下的判斷與拖曳的上下限差一點，放手那一刻面板就會跳一下。</remarks>
internal static class PreviewNumbers
{
    public static PreviewRectangle Normalize(PreviewRectangle rectangle) =>
        IsFinite(rectangle.Left) &&
        IsFinite(rectangle.Top) &&
        IsFinite(rectangle.Width) &&
        IsFinite(rectangle.Height)
            ? rectangle
            : default;

    public static double Positive(double value) => IsFinite(value) && value > 0 ? value : 1;

    public static double PositiveOrInfinity(double value) =>
        double.IsPositiveInfinity(value) || IsFinite(value) && value > 0
            ? value
            : double.PositiveInfinity;

    /// <summary>上限比下限小時以上限為準：畫面放不下最小尺寸，就只能更小。</summary>
    public static double Clamp(double value, double minimum, double maximum) =>
        Math.Min(Math.Max(value, Math.Min(minimum, maximum)), maximum);

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
