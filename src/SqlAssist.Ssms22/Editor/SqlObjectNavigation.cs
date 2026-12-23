using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Notifications;
using SqlAssist.Core.Parsing;
using SqlAssist.Core.Preview;
using SqlAssist.Metadata.Model;
using SqlAssist.Ssms22.Completion;
using SqlAssist.Ssms22.Preview;

namespace SqlAssist.Ssms22.Editor;

/// <summary>
/// 對編輯器裡某一個位置的物件做事：開結構預覽、開定義。
/// </summary>
/// <remarks>
/// 快捷鍵（F12、Ctrl+F12、工具選單）給的是游標，Ctrl＋點擊給的是滑鼠點到的位置，
/// 之後做的事一模一樣。各寫一份的下場是其中一份少了內建名稱那一條退路，
/// 或少了一句失敗訊息。回饋一律走狀態列：這些都綁在按鍵或點擊上，要按確定的
/// 對話框比沒反應更糟。
/// </remarks>
internal static class SqlObjectNavigation
{
    /// <summary>依點擊手勢派送；<see cref="SqlClickAction.None"/> 什麼都不做。</summary>
    public static void Run(SqlClickAction action, IWpfTextView view, SnapshotPoint point, IServiceProvider serviceProvider)
    {
        switch (action)
        {
            case SqlClickAction.ShowStructure:
                ShowStructure(view, point, serviceProvider);
                break;
            case SqlClickAction.GoToDefinition:
                GoToDefinition(view, point, serviceProvider);
                break;
        }
    }

    /// <summary>把 <paramref name="point"/> 處的物件定義開進新的查詢視窗。</summary>
    public static void GoToDefinition(ITextView view, SnapshotPoint point, IServiceProvider serviceProvider)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (!SqlCompletionServices.GetDefinitionOpener(view, serviceProvider).TryBegin(point))
        {
            SqlAssistStatusBar.Show(serviceProvider, NotRecognized(point));
        }
    }

    /// <summary>在浮動預覽顯示 <paramref name="point"/> 處的物件；內建名稱顯示完整說明。</summary>
    public static void ShowStructure(IWpfTextView view, SnapshotPoint point, IServiceProvider serviceProvider)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _ = ShowStructureAsync(view, point, serviceProvider);
    }

    /// <remarks>
    /// 沒有人接結果的工作，本身不能丟出例外——丟出去就是一個沒有人觀察的 Task 例外，
    /// 而使用者只看到按了沒反應。刻意不走 Guard：那一族是「這一輪安靜地不做」，
    /// 但這是使用者自己要求的，失敗一定要說得出原因。
    /// </remarks>
    private static async Task ShowStructureAsync(IWpfTextView view, SnapshotPoint point, IServiceProvider serviceProvider)
    {
        try
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var script = new SqlScriptTokens(point.Snapshot.GetText());
            var metadataService = SqlCompletionServices.GetMetadataService(view, serviceProvider);
            var reference = SqlIdentifierScanner.FindNameAt(
                script,
                point.Position,
                first => SqlScopeAnalyzer.NamesColumnOwner(script, first.Start, first.Name));
            var hasBuiltIn = SqlBuiltInDocCatalog.TryGetAt(script, reference, out var builtIn, out var builtInSpan);

            // 只有裝得滿一個視窗的說明才能搶答（Ctrl+F12 開的是同一個視窗，見
            // SqlBuiltInDoc.DeservesWindow）；查得到條目但只有一行摘要時不算——那種名稱
            // 交給下面的物件解析才問得到「這其實是使用者自己的物件」，不然系統程序與語句
            // 一律優先（PrecedesObjectResolution）會讓 ResolveAsync 完全不呼叫物件解析，
            // 使用者自己的同名物件就再也查不到，只留下一句「不是可辨識的資料庫物件」。
            var resolution = await SqlBuiltInObjectResolution.ResolveAsync(
                hasBuiltIn && builtIn.DeservesWindow ? builtIn : null,
                () => SqlObjectLocator.LocateAsync(
                    metadataService,
                    script,
                    point.Position,
                    CancellationToken.None,
                    NotificationOrigin.User)).ConfigureAwait(true);

            if (view.IsClosed)
            {
                return;
            }

            if (resolution.Location is { } location)
            {
                var anchor = point.Snapshot.CreateTrackingSpan(
                    new Span(location.Reference.Start, location.Reference.Length),
                    SpanTrackingMode.EdgeInclusive);

                if (SqlStructurePreview.GetOrCreate(view, serviceProvider) is { } preview)
                {
                    // 暫存資料表、資料表變數與 CTE 的結構在定位那一步就讀出來了；
                    // 它們不在中繼資料裡，交給一般載入路徑只會等到一句「沒有可用的連線」。
                    preview.Open(
                        PreviewTrigger.Command,
                        anchor,
                        SqlPreviewSubject.ForObject(
                            location.Object,
                            location.Detail is { } detail ? new SqlObjectStructure(detail) : null),
                        metadataService);
                    return;
                }

                SqlAssistStatusBar.Show(serviceProvider, EditorText.QueryWindowClosed);
                return;
            }

            // CONVERT、DATEADD、系統程序與語句都不是資料庫物件，但停在它們上面時要問的事
            // 一模一樣：這個名稱可以怎麼用。同一個視窗答得出來，只有真的裝得滿一個視窗才開
            // （SqlBuiltInDoc.DeservesWindow，與建議清單那條入口同一條規則）。
            if (resolution.BuiltIn is { } doc && doc.DeservesWindow &&
                SqlStructurePreview.GetOrCreate(view, serviceProvider) is { } builtInPreview)
            {
                builtInPreview.Open(
                    PreviewTrigger.Command,
                    point.Snapshot.CreateTrackingSpan(new Span(builtInSpan.Start, builtInSpan.Length), SpanTrackingMode.EdgeInclusive),
                    SqlPreviewSubject.ForBuiltIn(doc),
                    metadataService: null);
                return;
            }

            SqlAssistStatusBar.Show(serviceProvider, NotRecognized(point));
        }
        catch (Exception exception)
        {
            SqlAssistDiagnostics.WriteAlways($"開啟物件結構失敗：{exception}");
            SqlAssistStatusBar.Show(serviceProvider, EditorText.StructureFailed);
        }
    }

    /// <summary>
    /// 說出是哪一個名稱認不得。
    /// </summary>
    /// <remarks>
    /// 「游標處」這個說法在 Ctrl＋點擊時是錯的——游標根本沒動過；寫出名稱兩條路都對。
    /// 只讀那一行：這一句只為了拿名稱，不值得一次整份快照的字串複製。
    /// </remarks>
    private static string NotRecognized(SnapshotPoint point)
    {
        var line = point.GetContainingLine();
        return SqlIdentifierScanner.FindAt(line.GetText(), point.Position - line.Start.Position) is { } reference
            ? EditorText.NotDatabaseObject(reference.Name)
            : EditorText.NoObjectHere;
    }
}
