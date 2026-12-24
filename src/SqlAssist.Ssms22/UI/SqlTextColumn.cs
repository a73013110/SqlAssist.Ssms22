using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace SqlAssist.Ssms22.UI;

/// <summary>
/// 資料格的文字欄：顯示時收成一段並標出換行，編輯時整段展開。
/// </summary>
/// <remarks>
/// 內建的那一種兩邊都會藏字：顯示時列高切掉第二行以後、沒有省略號；編輯時是單行輸入欄，
/// 只露出游標停的最後一行，看起來像值被換成另一句。兩邊的規則都在樣式裡
/// （<see cref="SqlAssistChrome.CreateCellTextStyle"/>、<see cref="SqlAssistChrome.CreateCellEditorStyle"/>），
/// 這裡只負責換元件與按鍵。
///
/// 按鍵照試算表：Enter 確認並往下一列，Alt＋Enter 或 Shift＋Enter 換行。
/// </remarks>
internal class SqlTextColumn : DataGridTextColumn
{
    public SqlTextColumn()
    {
        ElementStyle = SqlAssistChrome.CreateCellTextStyle();
        EditingElementStyle = SqlAssistChrome.CreateCellEditorStyle();
    }

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem) => CreateText();

    /// <summary>顯示的那一格；衍生的欄可以在它外面再包一層。</summary>
    protected SqlHighlightText CreateText()
    {
        var text = new SqlHighlightText { Style = ElementStyle };
        BindingOperations.SetBinding(text, SqlHighlightText.SourceTextProperty, Binding);
        return text;
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
    {
        var box = (TextBox)base.GenerateEditingElement(cell, dataItem);

        // 多行輸入欄會把 Enter 當成換行；NotACommand 讓它不處理，按鍵照常傳到資料格去確認。
        box.InputBindings.Add(new KeyBinding(ApplicationCommands.NotACommand, Key.Enter, ModifierKeys.None));
        box.InputBindings.Add(new KeyBinding(EditingCommands.EnterLineBreak, Key.Enter, ModifierKeys.Alt));
        return box;
    }

    protected override object PrepareCellForEdit(FrameworkElement editingElement, RoutedEventArgs editingEventArgs)
    {
        var unedited = base.PrepareCellForEdit(editingElement, editingEventArgs);

        // 全選之後平台會捲到最後一行；長到出捲軸的那一格要從頭看起。
        if (editingElement is TextBox { SelectionLength: > 0 } box)
            box.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new System.Action(box.ScrollToHome));
        return unedited;
    }
}
