using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using SqlAssist.Core.Notifications;
using SqlAssist.Core.Storage;
using SqlAssist.Metadata.Dictionary;
using SqlAssist.Metadata.Querying;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Dictionary;

/// <summary>
/// 把選定的那幾張表匯出成一份檔案：在背景讀細節、組文件、寫檔，進度寫在清單上方那一條，結局送通知。
/// </summary>
/// <remarks>
/// 一次只跑一份，由 <see cref="IsRunning"/> 讓呼叫端停用入口。進度條的停止按鈕也接在這裡：
/// 停止的對象就是正在跑的這一份。
/// </remarks>
internal sealed class SqlSchemaExporter : IDisposable
{
    /// <summary>這一次 SSMS 執行期間上一次存到的資料夾；下一次從那裡開始。</summary>
    private static string? _folder;

    private readonly SqlProgressStrip _progress;

    /// <summary>成功時那一條停在「已匯出」一下再收起；與選取工具列「動作完成」同一個長度。</summary>
    private readonly DelayedAction _hide;

    private CancellationTokenSource? _running;
    private bool _disposed;

    public SqlSchemaExporter(Dispatcher dispatcher, SqlProgressStrip progress)
    {
        _progress = progress;
        _progress.StopRequested += (_, _) => _running?.Cancel();
        _hide = new DelayedAction(dispatcher, SqlAssistChrome.SelectionDoneHold, "收起匯出進度", _progress.Hide);
    }

    public bool IsRunning => _running is not null;

    /// <summary>開始或結束了一份；匯出入口的可用性跟著它。</summary>
    public event EventHandler? RunningChanged;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hide.Cancel();
        _running?.Cancel();
        RunningChanged = null;
    }

    /// <summary>存檔位置；同名檔案由原生對話框確認覆寫。取消時為 null。</summary>
    public static string? AskPath(DependencyObject owner, string database, SqlSchemaExportFormat format)
    {
        var extension = SqlSchemaDocument.ExtensionOf(format);
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(database.Select(value => Array.IndexOf(invalid, value) >= 0 ? '_' : value).ToArray());
        var dialog = new SaveFileDialog
        {
            Title = DictionaryText.ExportTitle,
            FileName = name + "_Schema_" + DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + extension,
            DefaultExt = extension,
            Filter = format == SqlSchemaExportFormat.Markdown ? DictionaryText.ExportMarkdownFilter : DictionaryText.ExportExcelFilter,
            OverwritePrompt = true,
            AddExtension = true,
            InitialDirectory = _folder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(SsmsWindows.OwnerOf(owner)) != true) return null;

        _folder = Path.GetDirectoryName(dialog.FileName);
        return dialog.FileName;
    }

    /// <summary>
    /// 跑完一份；停止與檔案系統的失敗都在這裡收尾，其餘例外往上交給呼叫端的邊界。
    /// </summary>
    /// <remarks>
    /// 寫檔走 <see cref="AtomicFile"/>：停止、失敗或目的檔被 Excel 開著時，使用者原本的那一份不會被寫壞成半份。
    /// 讀不到細節（沒有權限）時照樣匯出，那幾欄留空、通知降級說清楚，而不是整個不給。
    /// </remarks>
    /// <param name="descriptions">在 UI 執行緒上拍好的說明；見 <see cref="SqlDictionaryBrowserModel.SnapshotDescriptions"/>。</param>
    public async Task RunAsync(ISqlConnectionSource source, string server, string database,
        IReadOnlyList<SqlDictionaryObject> objects, Func<SqlDescriptionTarget, string, string> descriptions,
        SqlSchemaExportOptions options, string path)
    {
        if (_disposed || IsRunning) return;

        using var running = new CancellationTokenSource();
        var token = running.Token;
        SetRunning(running);

        using var notification = NotificationCenter.Default.Begin(NotificationCatalog.ExportingSchema,
            NotificationKind.Dictionary, NotificationOrigin.User, NotificationLevel.Info, database);
        _hide.Cancel();
        _progress.Show(DictionaryText.ExportReading, null);
        var hold = false;

        try
        {
            var written = Progress(objects, running);
            var complete = await Task.Run(() => Write(source, server, database, objects, descriptions, options, path, written, token), token)
                .ConfigureAwait(true);

            var done = complete ? DictionaryText.ExportDone(objects.Count) : DictionaryText.ExportDetailsMissing(objects.Count);
            if (!complete) notification.Degrade();
            notification.Report(done);
            hold = true;
            if (!_disposed) _progress.Show(done, 1);
        }
        catch (OperationCanceledException)
        {
            notification.Cancel();
        }
        catch (Exception failure) when (AtomicFile.IsFailure(failure))
        {
            notification.Fail();
            NotifyFailure(database, failure);
        }
        catch
        {
            notification.Fail();
            throw;
        }
        finally
        {
            SetRunning(null);
            if (!_disposed)
            {
                if (hold) _hide.Restart();
                else _progress.Hide();
            }
        }

        if (hold && options.OpenAfter) Open(path, database);
    }

    /// <returns>讀得到細節才是 true；讀不到時那幾欄留空。</returns>
    private static bool Write(ISqlConnectionSource source, string server, string database,
        IReadOnlyList<SqlDictionaryObject> objects, Func<SqlDescriptionTarget, string, string> descriptions,
        SqlSchemaExportOptions options, string path, IProgress<int> written, CancellationToken token)
    {
        var details = SqlSchemaDetails.TryLoad(source, options.IncludeRows, token);
        var document = SqlSchemaDocument.Build(server, database, objects, descriptions, details ?? SqlSchemaDetails.Empty, DateTime.Now);

        written.Report(0);
        AtomicFile.Write(path, stream => document.Write(options.Format, stream, written.Report, token),
            exception => SqlAssistDiagnostics.WriteAlways("刪除匯出暫存檔失敗：" + exception.Message));
        return details is not null;
    }

    /// <summary>一張表推一格；晚到的回報（這一份已經停止或結束）不蓋掉後來的字。</summary>
    private IProgress<int> Progress(IReadOnlyList<SqlDictionaryObject> objects, CancellationTokenSource running) =>
        new Progress<int>(count =>
        {
            if (!ReferenceEquals(_running, running) || running.IsCancellationRequested) return;
            // count 是已經寫完幾張；字上寫的是正在寫的那一張。
            var index = Math.Min(count, objects.Count - 1);
            _progress.Show(DictionaryText.ExportWriting(index + 1, objects.Count, objects[index].DisplayName), (double)count / objects.Count);
        });

    private void SetRunning(CancellationTokenSource? running)
    {
        _running = running;
        RunningChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>用這種檔案的預設程式打開；沒有關聯的程式時送失敗通知，檔案已經存好了。</summary>
    private static void Open(string path, string database)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception failure) when (failure is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            NotifyFailure(database, failure);
        }
    }

    private static void NotifyFailure(string database, Exception failure) =>
        NotificationCenter.Default.Post(NotificationCatalog.ExportingSchema, NotificationKind.Dictionary, NotificationOrigin.User,
            NotificationLevel.Info, NotificationStatus.Failed, database, message: failure.Message);
}
