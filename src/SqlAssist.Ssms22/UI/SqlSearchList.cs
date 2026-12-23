using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using SqlAssist.Ssms22.Search;

namespace SqlAssist.Ssms22.UI;

/// <summary>結果列上的操作；按鈕以它為 Tag，不拿圖示或文字當識別。</summary>
internal enum SqlSearchRowAction
{
    /// <summary>把這一筆的定義開進新的查詢視窗。</summary>
    Activate,

    /// <summary>在物件總管上展開到這一筆並選取它。</summary>
    SelectInExplorer,

    /// <summary>把這一筆的限定名稱放上剪貼簿。</summary>
    Copy
}

/// <summary>結果列的操作：主要動作（移至定義）在前，其餘照使用頻率。</summary>
/// <remarks>沒有「在預覽中顯示」：左鍵點一下就是預覽，停駐時多一顆同義的按鈕只是讓其餘幾顆更難找。</remarks>
internal sealed class SqlSearchRowCommand : SqlRowCommand<SqlSearchRowAction>
{
    private SqlSearchRowCommand(SqlSearchRowAction action, SqlIcon icon, Func<string> label) : base(action, icon, label)
    {
    }

    public static IReadOnlyList<SqlSearchRowCommand> All { get; } = new[]
    {
        // 結果不在查詢視窗那一台時會開未連線的視窗，名稱上要先說，所以名稱與提示都讀列上的屬性。
        new SqlSearchRowCommand(SqlSearchRowAction.Activate, SqlIcon.Open, () => SqlSearchText.Activate)
        {
            IsPrimary = true,
            AvailabilityPath = nameof(SqlSearchRow.CanActivate),
            LabelPath = nameof(SqlSearchRow.ActivateLabel),
            ToolTipPath = nameof(SqlSearchRow.ActivateToolTip)
        },
        new SqlSearchRowCommand(SqlSearchRowAction.SelectInExplorer, SqlIcon.Locate, () => SqlSearchText.SelectInExplorer)
        {
            AvailabilityPath = nameof(SqlSearchRow.CanSelectInExplorer)
        },
        new SqlSearchRowCommand(SqlSearchRowAction.Copy, SqlIcon.Copy, () => SqlSearchText.CopyQualifiedName) { IsInPreview = false }
    };

    /// <summary>預覽工具列上的列操作：<see cref="All"/> 裡 <see cref="IsInPreview"/> 的那幾個，順序不變。</summary>
    public static IReadOnlyList<SqlSearchRowCommand> Preview { get; } = All.Where(command => command.IsInPreview).ToArray();

    /// <summary>是否也排在預覽工具列上。</summary>
    /// <remarks>
    /// 預覽工具列上的複製作用在畫面上那一份定義；「複製限定名稱」作用在列本身，放進去就是兩顆同一個
    /// 圖示的複製並排，只剩提示分得出來。名稱在清單上本來就拿得到（停駐、快捷選單、Ctrl+C），
    /// 所以預覽不放它，而不是替兩顆各找一個讀不出差別的圖示。
    /// </remarks>
    public bool IsInPreview { get; private init; } = true;
}

/// <summary>
/// 搜尋結果清單：一疊平的列，命中部位由每一列自己的徽章表達。
/// </summary>
/// <remarks>
/// 不再分組。分組把同一批結果切成「名稱」「欄位」「定義本文」三疊，而使用者要找的那一筆
/// 可能在第三疊的底下——在停靠面板裡那等於看不到。改成每一列掛一顆徽章，並把排序交給使用者
/// （相關度／名稱／種類）；少了 <c>CollectionViewSource</c> 的分組，虛擬化也不再需要
/// <c>IsVirtualizingWhenGrouping</c> 這種容易漏掉的開關。
///
/// 開啟是明確動作（雙擊或 Enter），不是選取的副作用；選取只換預覽。與 SQL Memory 的清單
/// 同一條規則，理由也相同：選取會被方向鍵連續觸發。
/// </remarks>
internal sealed class SqlSearchList : SqlCardListBase<SqlSearchRowAction>
{
    public SqlSearchList()
    {
        // 結果沒有刪除動作；留著 IsRemoving 的繫結只會在每一列上找一個不存在的屬性。
        ItemContainerStyle = SqlAssistChrome.CreateSqlCardStyle(removable: false, checkable: true);
        ItemTemplate = SqlAssistChrome.CreateSearchHitTemplate();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Ctrl+C 在清單上就是複製這一筆的限定名稱；使用者不必先展開預覽再去按那顆按鈕。
        // 多選模式中讓給選取的複製動作（由基底的快捷鍵派送），複製的是勾起來的那幾筆。
        if (!e.Handled && e.Key == Key.C && e.KeyboardDevice.Modifiers == ModifierKeys.Control &&
            Selection is not { IsActive: true } && IsRowContent(e.OriginalSource))
        {
            e.Handled = true;
            RequestAction(SqlSearchRowAction.Copy);
        }

        base.OnPreviewKeyDown(e);
    }
}
