using System;
using System.Runtime.InteropServices;
using System.Windows;
using SqlAssist.Core.Notifications;
using SqlAssist.Ssms22.Connections;
using SqlAssist.Ssms22.Settings;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 停靠的結構預覽：從浮動預覽「移到工具視窗」的那一份。
/// </summary>
/// <remarks>
/// 浮動預覽屬於一個編輯器——換分頁就藏起來、只能擺在 SSMS 視窗之內。要一直開著對照、
/// 在另一個查詢視窗裡照著寫、或放到另一台螢幕的，交給殼層的停靠系統，這些它本來就會。
/// 內容與分層載入和浮動預覽同一份（<see cref="SqlStructurePanel"/>、<see cref="SqlStructurePresenter"/>），
/// 只是沒有外殼：圓角、握把、圖釘與進出場都是浮在編輯器上才需要的。
///
/// 只有一扇：再移一次就換掉內容。要同時對照好幾張表是多開幾扇的事，接縫在 <see cref="Show"/>。
/// </remarks>
[Guid("d4746618-0dcd-40bd-a5ad-8ec33078a641")]
public sealed class SqlStructureToolWindow : SqlToolWindowPane
{
    private SqlStructurePresenter? _presenter;
    private SqlPreviewSubject? _subject;
    private SqlMetadataService? _service;

    protected override string Title => _subject is { } subject
        ? PreviewText.ToolWindowCaptionFor(subject.Label)
        : PreviewText.ToolWindowCaption;

    /// <summary>主體記在這一扇，不必當狀態帶：換語言重建之後再畫一次同一個。</summary>
    protected override FrameworkElement CreateContent(SqlAssistPackage package, object? state)
    {
        var panel = new SqlStructurePanel(textView: null) { StatusInset = 14 };
        SqlAssistSurface.FocusOnFind(panel, "結構工具窗搜尋快捷鍵", () => panel.SearchInput);
        _presenter = new SqlStructurePresenter(
            package, panel, panel.Dispatcher, NotificationOrigin.User, () => PreviewText.ToolWindowCaption);
        Render(panel);
        return panel;
    }

    protected override void FocusContent() => (Browser as SqlStructurePanel)?.SearchInput.Focus();

    /// <summary>打開工具視窗並換上這一份，焦點落在搜尋框。</summary>
    internal static void Show(IServiceProvider serviceProvider, SqlPreviewSubject subject, SqlMetadataService? service) =>
        Open<SqlStructureToolWindow>(serviceProvider, PreviewText.ToolWindowMissing, PreviewText.ToolWindowOpenFailed,
            window =>
            {
                window._subject = subject;
                window._service = service;
                window.Caption = window.Title;
                if (window.Browser is SqlStructurePanel panel) window.Render(panel);
                window.FocusContent();
            });

    private void Render(SqlStructurePanel panel)
    {
        if (_subject is not { } subject)
        {
            return;
        }

        panel.ApplyFontSize(SqlAssistSettingsStore.Current.PreviewFontSize);
        _presenter?.Show(subject, _service);
    }

    protected override void ReleaseContent()
    {
        _presenter?.Dispose();
        _presenter = null;
        base.ReleaseContent();
    }
}
