using System;
using System.IO;

namespace SqlAssist.Core.Storage;

/// <summary>
/// 整份寫完才換成正式的檔名：寫到一半失敗、取消或當掉時，原本那一份原封不動。
/// </summary>
/// <remarks>
/// 換上去用 <see cref="File.Replace(string, string, string)"/>，不是先刪再搬：刪掉之後搬不過去
/// （磁碟剛好滿、防毒正握著新檔）的那一次，兩份都沒了。
///
/// 暫存檔放在同一個資料夾：不同磁碟區之間的搬移是複製，不是原子的。名稱帶一段隨機碼：SSMS 可以同時
/// 開好幾個行程，固定的名稱會互相覆寫尚未寫完的內容，也可能蓋掉使用者自己的檔案。
/// </remarks>
public static class AtomicFile
{
    /// <param name="write">把內容寫進去；擲出任何例外都等於這一次沒有發生。</param>
    /// <param name="cleanupFailed">
    /// 暫存檔刪不掉。只告知、不擲出：從 <c>finally</c> 丟出去的例外會取代正在往上傳的那一個，
    /// 使用者看到的就會是「刪不掉暫存檔」而不是「磁碟已滿」。
    /// </param>
    public static void Write(string path, Action<Stream> write, Action<Exception>? cleanupFailed = null)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
        if (write is null) throw new ArgumentNullException(nameof(write));

        if (Path.GetDirectoryName(path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) write(stream);

            if (File.Exists(path)) File.Replace(temporary, path, destinationBackupFileName: null);
            else File.Move(temporary, path);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            catch (Exception exception) when (IsFailure(exception))
            {
                cleanupFailed?.Invoke(exception);
            }
        }
    }

    /// <summary>檔案系統說不行（滿了、被鎖住、沒有權限、路徑不合法），而不是程式寫錯。</summary>
    public static bool IsFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or NotSupportedException;
}
