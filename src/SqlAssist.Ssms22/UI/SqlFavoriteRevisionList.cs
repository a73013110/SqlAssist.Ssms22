using System;
using System.Collections.Generic;
using SqlAssist.Ssms22.SqlMemory;

namespace SqlAssist.Ssms22.UI;

/// <summary>版本時間軸的列操作；列上按鈕、快捷選單與右側差異面板都以它為 Tag。</summary>
internal enum SqlFavoriteRevisionAction { Preview, Open, Copy, Revert }

/// <summary>版本的操作：動線固定為「看 → 帶走 → 會產生新版本的操作」。</summary>
/// <remarks>
/// 回溯不刪也不改寫任何版本，但會讓收藏多一筆目前版本，所以和「新增至收藏」同用收藏色調，而不是破壞性的紅色。
/// </remarks>
internal sealed class SqlFavoriteRevisionCommand : SqlRowCommand<SqlFavoriteRevisionAction>
{
    private SqlFavoriteRevisionCommand(SqlFavoriteRevisionAction action, SqlIcon icon, Func<string> label) : base(action, icon, label)
    {
    }

    public static IReadOnlyList<SqlFavoriteRevisionCommand> All { get; } = new[]
    {
        new SqlFavoriteRevisionCommand(SqlFavoriteRevisionAction.Preview, SqlIcon.Preview, () => SqlMemoryViewText.PreviewRevision),
        new SqlFavoriteRevisionCommand(SqlFavoriteRevisionAction.Open, SqlIcon.Open, () => SqlMemoryViewText.OpenRevisionQuery),
        new SqlFavoriteRevisionCommand(SqlFavoriteRevisionAction.Copy, SqlIcon.Copy, () => SqlMemoryViewText.CopyRevisionSql),
        new SqlFavoriteRevisionCommand(SqlFavoriteRevisionAction.Revert, SqlIcon.Revert, () => SqlMemoryViewText.RevertToNewRevision)
        {
            IsSeparated = true, Tone = SqlActionTone.Favorite, HiddenOnCurrent = true,
            LabelPath = nameof(SqlFavoriteRevisionRow.RevertLabel), AvailabilityPath = nameof(SqlFavoriteRevisionRow.CanRevert)
        },
    };

    /// <summary>目前版本不能回溯成自己；收起而不是停用佔位。</summary>
    public bool HiddenOnCurrent { get; private init; }

    public bool AppliesTo(bool current) => !(HiddenOnCurrent && current);

    public static SqlFavoriteRevisionCommand For(SqlFavoriteRevisionAction action) => Find(All, action);
}

/// <summary>收藏版本時間軸；鍵盤、續頁與按鈕派送與 History 清單共用基底。</summary>
internal sealed class SqlFavoriteRevisionList : SqlCardListBase<SqlFavoriteRevisionAction>
{
    public SqlFavoriteRevisionList(bool? motion = null)
    {
        ItemContainerStyle = SqlAssistChrome.CreateRevisionItemStyle(motion);
        ItemTemplate = SqlAssistChrome.CreateRevisionItemTemplate();
    }
}
