using System;
using System.IO;
using System.Linq;
using Xunit;

namespace SqlAssist.Ssms22.Tests;

/// <summary>
/// 直接讀原始碼的測試共用的入口：接線寫在平台層、跑不起來的地方，只能檢查原始碼有沒有接上。
/// </summary>
internal static class RepositorySource
{
    /// <summary>方案根目錄；測試從輸出目錄執行，往上找到方案檔為止。</summary>
    public static string Root { get; } = FindRoot();

    public static string ProductDirectory { get; } = Path.Combine(Root, "src", "SqlAssist.Ssms22");

    public static string TestsDirectory { get; } = Path.Combine(Root, "tests");

    public static string ReadProduct(string relativePath) =>
        File.ReadAllText(Path.Combine(ProductDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>目錄下進版控的原始檔；建置輸出裡有產生的副本，掃進來會對同一行報兩次。</summary>
    public static string[] Files(string directory, params string[] extensions) =>
        Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories)
            .Where(path => extensions.Contains(Path.GetExtension(path), StringComparer.Ordinal))
            .Where(path => !path.Substring(directory.Length).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .ToArray();

    /// <summary>兩個標記之間的那一段；標記不在就是接線被搬走了，測試要跟著改。</summary>
    public static string Section(string source, string start, string end)
    {
        var from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.InRange(from, 0, int.MaxValue);
        var to = source.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Assert.InRange(to, from, int.MaxValue);
        return source.Substring(from, to - from);
    }

    private static string FindRoot()
    {
        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "SqlAssist.Ssms22.sln"))) return current.FullName;
        }

        throw new DirectoryNotFoundException("SqlAssist.Ssms22.sln");
    }
}
