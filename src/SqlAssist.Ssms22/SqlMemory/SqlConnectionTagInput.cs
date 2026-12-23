using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SqlAssist.Core.SqlMemory;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.SqlMemory;

/// <summary>
/// 伺服器／資料庫名稱欄位：可自由輸入，下拉列出紀錄中出現過的名稱，減少一字之差篩不到的情形。
/// </summary>
/// <remarks>收藏編輯器與清除紀錄對話框共用；精確比對，留空表示不限。</remarks>
internal static class SqlConnectionTagInput
{
    public static TextBox CreateInput()
    {
        var input = SqlAssistChrome.CreateTextBox(SqlAssistChrome.DefaultMetrics);
        input.MaxLength = SqlFavoriteSave.MaxTagLength;
        input.ToolTip = FavoriteText.ExactNameToolTip;
        return input;
    }

    /// <param name="server">列資料庫時限定的伺服器；回傳 null 表示所有伺服器。</param>
    /// <param name="includeFavorites">是否把只在收藏標註出現過的名稱補在後面。</param>
    public static System.Windows.Controls.Border CreateBar(SqlAssistPackage package, SqlIcon icon, TextBox input, string label,
        bool databases, Func<string?> server, bool includeFavorites, Action<string> report)
    {
        var dropDown = SqlAssistChrome.CreateChevronButton(FavoriteText.ChooseKnown(label));
        var menu = SqlAssistChrome.CreateMenu();
        menu.PlacementTarget = input;
        menu.Placement = PlacementMode.Bottom;
        dropDown.Click += (_, _) =>
        {
            if (SqlPopupToggle.ClosedByThisPress(dropDown, menu)) return;
            _ = SqlMemoryActions.RunAsync(
                () => OpenSuggestionsAsync(package, menu, input, label, databases, server(), includeFavorites, report), report);
        };
        return SqlAssistChrome.CreateInputBar(icon, input, dropDown);
    }

    private static async Task OpenSuggestionsAsync(SqlAssistPackage package, ContextMenu menu, TextBox input, string label,
        bool databases, string? server, bool includeFavorites, Action<string> report)
    {
        if (!SqlMemoryHost.Runtime.IsAvailable) { report(FavoriteText.NotReady); return; }
        var names = new List<string>();
        // 最近使用的連線在前，只在收藏標註出現過的名稱補在後面；同名只列一次。
        foreach (var favorites in includeFavorites ? new[] { false, true } : new[] { false })
            foreach (var name in await SqlMemoryHost.Runtime.ReadConnectionFacetsAsync(
                new SqlConnectionFacetRequest(favorites, databases, SqlConnectionNames.One(server)), package.DisposalToken))
                if (!names.Contains(name)) names.Add(name);

        menu.Items.Clear();
        menu.Items.Add(SqlAssistChrome.CreateMenuItem(FavoriteText.ClearLabel(label), input.Clear, SqlIcon.Clear));
        menu.Items.Add(new Separator());
        if (names.Count == 0) menu.Items.Add(new MenuItem { Header = FavoriteText.NoKnownNames(label), IsEnabled = false });
        foreach (var name in names)
        {
            var item = SqlAssistChrome.CreateMenuItem(name, () => { input.Text = name; input.CaretIndex = name.Length; });
            item.IsCheckable = true;
            item.IsChecked = string.Equals(name, input.Text.Trim(), StringComparison.Ordinal);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
