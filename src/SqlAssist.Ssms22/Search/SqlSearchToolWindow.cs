using System.Runtime.InteropServices;
using System.Windows;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Search;

[Guid("7d2f8c14-6b3a-4e91-9c05-2a8f4d61b7e3")]
public sealed class SqlSearchToolWindow : SqlToolWindowPane
{
    protected override string Title => "SQL Search";

    protected override FrameworkElement CreateContent(SqlAssistPackage package, object? state)
    {
        var browser = new SqlSearchBrowser(package);
        if (state is string searchText) browser.SearchText = searchText;
        return browser;
    }

    /// <summary>只帶搜尋字串：範圍與結果跟著它重搜，比對方式本來就存在狀態裡。</summary>
    protected override object? CaptureState() => (Browser as SqlSearchBrowser)?.SearchText;

    protected override void FocusContent() => (Browser as SqlSearchBrowser)?.FocusSearch();

    internal static void Show(SqlAssistPackage package) =>
        Open<SqlSearchToolWindow>(package, SqlSearchText.ToolWindowMissing, SqlSearchText.OpenFailed, window => window.FocusContent());
}
