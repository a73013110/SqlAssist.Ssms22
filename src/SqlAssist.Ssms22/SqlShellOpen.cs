using System.Diagnostics;
using System.IO;

namespace SqlAssist.Ssms22;

/// <summary>交給作業系統打開檔案、網址與檔案總管。</summary>
/// <remarks>
/// 失敗（沒有關聯的程式、沒有預設瀏覽器）原樣丟出去：要不要說給使用者聽由呼叫端的邊界決定。
/// 網址的形狀檢查也留在呼叫端：交給殼層的字串真的會執行東西，只有它知道哪些來源可信。
/// </remarks>
internal static class SqlShellOpen
{
    /// <summary>用預設程式打開；檔案、資料夾與網址都行。</summary>
    public static void Target(string target)
    {
        // 交給既有的瀏覽器或檔案總管時沒有新的處理序，回來的是 null。
        using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    /// <summary>在檔案總管中選到這個檔案；檔案還不在時開它該在的資料夾，沒有就先建。</summary>
    /// <remarks>開一個空資料夾比按了沒反應清楚，之後寫出來的檔案也落在這裡。</remarks>
    public static void Reveal(string filePath)
    {
        if (File.Exists(filePath))
        {
            using var process = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"")
            {
                UseShellExecute = true
            });
            return;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
        Directory.CreateDirectory(directory);
        Target(directory);
    }
}
