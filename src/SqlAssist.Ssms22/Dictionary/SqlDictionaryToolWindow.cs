using System.Runtime.InteropServices;
using System.Windows;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Dictionary;

[Guid("3b8e51c7-9a24-4f6d-b0e3-5c17d2a94f68")]
public sealed class SqlDictionaryToolWindow : SqlToolWindowPane
{
    protected override string Title => DictionaryText.Caption;

    protected override FrameworkElement CreateContent(SqlAssistPackage package, object? state) =>
        new SqlDictionaryBrowser(package, state as SqlDictionaryBrowserModel);

    /// <summary>模型跟著走，還沒套用的說明變更才不會因為換了介面語言就不見。</summary>
    protected override object? CaptureState() => (Browser as SqlDictionaryBrowser)?.Model;

    protected override void FocusContent() => (Browser as SqlDictionaryBrowser)?.FocusFilter();

    internal static void Show(SqlAssistPackage package) =>
        Open<SqlDictionaryToolWindow>(package, DictionaryText.ToolWindowMissing, DictionaryText.OpenFailed, window => window.FocusContent());
}
