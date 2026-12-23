using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace SqlAssist.Ssms22.Tests;

/// <summary>離屏渲染的圖留一份給人看；那是 WPF 畫的，不是 SSMS 實機截圖。</summary>
internal static class VisualOutput
{
    /// <summary>
    /// 這個工作階段畫不畫得出像素。
    /// </summary>
    /// <remarks>
    /// 遠端桌面中斷或鎖定之後，連純色方塊都只畫得出透明像素。那時候照樣存檔，
    /// 就會拿一整批空白圖蓋掉先前畫好、等著給人看的那一批。
    /// </remarks>
    private static readonly Lazy<bool> CanRender = new(() =>
    {
        var probe = new DrawingVisual();
        using (var drawing = probe.RenderOpen()) drawing.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 1, 1));
        return AlphaAtOrigin(Render(probe, 1, 1)) != 0;
    });

    /// <summary>斷言本身就在看像素的測試先問這一支；畫不出來是略過，不是通過。</summary>
    public static void SkipUnlessRenderable() =>
        Assert.SkipUnless(CanRender.Value, "目前工作階段的 WPF 離屏渲染只回傳透明像素；需在可渲染的桌面執行視覺驗收。");

    public static RenderTargetBitmap Render(Visual surface, double width, double height, int dpi = 96)
    {
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(width * dpi / 96), (int)Math.Ceiling(height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        return bitmap;
    }

    /// <summary>畫一份存成圖檔；畫不出像素的工作階段什麼都不做。</summary>
    /// <param name="name">不含副檔名；帶子資料夾時用 <c>/</c>。</param>
    public static void Save(Visual surface, double width, double height, string name, int dpi = 96)
    {
        if (!CanRender.Value) return;

        var path = Path.Combine(RepositorySource.Root, "artifacts", "theme-qa", name.Replace('/', Path.DirectorySeparatorChar) + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Render(surface, width, height, dpi)));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>每一種常用 DPI 各存一份，檔名後面接 DPI。</summary>
    public static void SaveAtEveryDpi(Visual surface, double width, double height, string name)
    {
        foreach (var dpi in new[] { 96, 144, 192 }) Save(surface, width, height, $"{name}-{dpi}", dpi);
    }

    private static byte AlphaAtOrigin(BitmapSource bitmap)
    {
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
        return pixel[3];
    }
}
