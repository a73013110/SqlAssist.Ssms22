using System.IO;
using System.Windows.Media.Imaging;

namespace SqlAssist.Ssms22.Tests;

/// <summary>離屏渲染的圖留一份給人看；那是 WPF 畫的，不是 SSMS 實機截圖。</summary>
internal static class VisualOutput
{
    /// <param name="name">不含副檔名；帶子資料夾時用 <c>/</c>。</param>
    public static void Save(BitmapSource bitmap, string name)
    {
        var path = Path.Combine(RepositorySource.Root, "artifacts", "theme-qa", name.Replace('/', Path.DirectorySeparatorChar) + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
