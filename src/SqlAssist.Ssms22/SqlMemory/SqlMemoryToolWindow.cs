using System.Runtime.InteropServices;
using System.Windows;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.SqlMemory;

/// <summary>工具窗開啟時要顯示的頁面；命令與通知共用。</summary>
internal enum SqlMemoryPage { History, Favorites, Usage }

[Guid("0b670847-3f0c-4523-b5ce-e987833ade19")]
public sealed class SqlMemoryToolWindow : SqlToolWindowPane
{
    protected override string Title => "SQL Memory";

    protected override FrameworkElement CreateContent(SqlAssistPackage package, object? state)
    {
        var browser = new SqlMemoryBrowser(package);
        if (state is State kept) browser.Restore(kept.Page, kept.SearchText);
        return browser;
    }

    protected override object? CaptureState() =>
        Browser is SqlMemoryBrowser browser ? new State(browser.Page, browser.SearchText) : null;

    internal static void Show(SqlAssistPackage package, SqlMemoryPage page = SqlMemoryPage.History) =>
        Open<SqlMemoryToolWindow>(package, SqlMemoryUiText.ToolWindowMissing, SqlMemoryUiText.OpenFailedTitle,
            window => (window.Browser as SqlMemoryBrowser)?.ShowPage(page));

    /// <summary>換語言時帶過去的分頁與搜尋字串。</summary>
    private sealed record State(SqlMemoryPage Page, string SearchText);
}
