using System;
using System.Collections.Generic;
using System.Windows.Input;
using SqlAssist.Core.Localization;
using SqlAssist.Ssms22.SqlMemory;

namespace SqlAssist.Ssms22.UI;

/// <summary>卡片、快捷選單與 Preview 共用的列操作；按鈕以它為 Tag，不拿圖示名稱當動作識別。</summary>
internal enum SqlMemoryRowAction { Copy, Open, AddFavorite, Edit, Revisions, Delete }

/// <summary>操作適用於哪一種列；卡片模板與快捷選單都依它隱藏，不用停用的灰色按鈕佔位。</summary>
internal enum SqlMemoryRowKind { Any, History, Favorite }

/// <summary>SQL Memory 的列操作。</summary>
/// <remarks>
/// 動線固定為「主要動作 → 一般安全操作 → 收藏管理 → 破壞性操作」；呼叫端只能整段跳過不適用的項目，不得自己重排。
/// </remarks>
internal sealed class SqlMemoryRowCommand : SqlRowCommand<SqlMemoryRowAction>
{
    private SqlMemoryRowCommand(SqlMemoryRowAction action, SqlIcon icon, Func<string> label, SqlMemoryRowKind kind = SqlMemoryRowKind.Any)
        : base(action, icon, label) => Kind = kind;

    public static IReadOnlyList<SqlMemoryRowCommand> All { get; } = new[]
    {
        new SqlMemoryRowCommand(SqlMemoryRowAction.Open, SqlIcon.Open, () => SqlMemoryViewText.OpenInNewQuery) { IsPrimary = true },
        new SqlMemoryRowCommand(SqlMemoryRowAction.Copy, SqlIcon.Copy, () => SqlMemoryViewText.CopySql),
        new SqlMemoryRowCommand(SqlMemoryRowAction.AddFavorite, SqlIcon.Favorite, () => SqlMemoryViewText.AddToFavorites, SqlMemoryRowKind.History)
        {
            Tone = SqlActionTone.Favorite
        },
        // 名稱、標註與 SQL 在同一個編輯器一次儲存，不拆成兩個各自做版本檢查的對話框。
        new SqlMemoryRowCommand(SqlMemoryRowAction.Edit, SqlIcon.Edit, () => SqlMemoryViewText.EditFavorite, SqlMemoryRowKind.Favorite),
        new SqlMemoryRowCommand(SqlMemoryRowAction.Revisions, SqlIcon.History, () => SqlMemoryViewText.RevisionHistory, SqlMemoryRowKind.Favorite),
        // 破壞性操作與其他操作隔開，並一律經確認；標籤依列種類說清楚刪的是紀錄還是收藏。
        new SqlMemoryRowCommand(SqlMemoryRowAction.Delete, SqlIcon.Remove, () => CommonText.Delete)
        {
            LabelPath = nameof(SqlMemoryRow.DeleteLabel), IsSeparated = true, Tone = SqlActionTone.Danger
        },
    };

    public SqlMemoryRowKind Kind { get; }

    public bool AppliesTo(bool favorite) =>
        Kind == SqlMemoryRowKind.Any || (Kind == SqlMemoryRowKind.Favorite) == favorite;

    public static SqlMemoryRowCommand For(SqlMemoryRowAction action) => Find(All, action);
}

/// <summary>History／Favorites 共用的清單；卡片樣板與 Delete 鍵是這份清單自己的，其餘路徑在基底。</summary>
internal sealed class SqlMemoryList : SqlCardListBase<SqlMemoryRowAction>
{
    public SqlMemoryList()
    {
        ItemContainerStyle = SqlAssistChrome.CreateSqlCardStyle(checkable: true);
        ItemTemplate = SqlAssistChrome.CreateSqlSummaryTemplate();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Delete 與檔案總管相同：只對聚焦的卡片發出請求，是否刪除仍由確認框決定。
        if (e.Key == Key.Delete && e.KeyboardDevice.Modifiers == ModifierKeys.None && IsRowContent(e.OriginalSource))
        { e.Handled = true; RequestAction(SqlMemoryRowAction.Delete); }
        base.OnPreviewKeyDown(e);
    }
}
