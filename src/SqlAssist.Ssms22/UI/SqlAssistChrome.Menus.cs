using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace SqlAssist.Ssms22.UI;

/// <summary>快捷選單：自己的視窗要另外接上主題資源，漏掉的那一份在深色主題裡是白底。</summary>
internal static partial class SqlAssistChrome
{
    /// <summary>跟著主題走的快捷選單。</summary>
    public static ContextMenu CreateMenu(params Control[] items)
    {
        var menu = new ContextMenu();
        VsThemeBrushes.Apply(menu);
        foreach (var item in items) menu.Items.Add(item);
        return menu;
    }

    /// <param name="click">例外由呼叫端的使用者動作邊界接住；選單自己不吞也不回報。</param>
    public static MenuItem CreateMenuItem(string header, Action click, SqlIcon? icon = null, string? toolTip = null)
    {
        var item = new MenuItem { Header = header, ToolTip = toolTip };
        if (icon is { } glyph) item.Icon = CreateIcon(glyph);
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>
    /// 清單列的快捷選單：與列上那一排、預覽工具列同一份命令、同一個順序。
    /// </summary>
    /// <remarks>
    /// 適不適用與做不做得到在<b>打開的那一刻</b>才問：兩者都可能取決於宿主狀態，不是列自己的屬性。
    /// 不適用的收起，連同它前面那條分隔線；做不到的停用，使用者才看得出這件事存在。
    /// 沒有選取任何一列時整份停用。
    /// </remarks>
    /// <param name="current">目前的焦點列；沒有時是 null。</param>
    /// <param name="guard">這個視窗的使用者動作邊界：點擊與打開都從它走。</param>
    /// <param name="describe">這一列上做這件事會怎樣；空字串不掛提示框。</param>
    public static ContextMenu CreateRowMenu<TCommand, TRow>(IReadOnlyList<TCommand> commands, Func<TRow?> current,
        Action<Action> guard, Action<TCommand> run, Func<TCommand, TRow, bool> canRun,
        Func<TCommand, TRow, bool>? applies = null, Func<TCommand, TRow, string>? describe = null)
        where TCommand : SqlRowCommand where TRow : class
    {
        var menu = CreateMenu();
        var entries = new List<(MenuItem Item, TCommand Command)>();
        foreach (var command in commands)
        {
            var item = CreateMenuItem(command.Label, () => guard(() => run(command)), command.Icon);
            if (command.LabelPath is { } label)
                item.SetBinding(HeaderedItemsControl.HeaderProperty, new Binding(label) { FallbackValue = command.Label });
            if (command.IsSeparated)
            {
                var separator = new Separator();
                separator.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(UIElement.Visibility)) { Source = item });
                menu.Items.Add(separator);
            }

            menu.Items.Add(item);
            entries.Add((item, command));
        }

        menu.Opened += (_, _) => guard(() =>
        {
            var row = current();
            menu.DataContext = row;
            foreach (var (item, command) in entries)
            {
                item.Visibility = VisibleWhen(row is null || applies is null || applies(command, row));
                item.IsEnabled = row is not null && canRun(command, row);
                item.ToolTip = row is not null && describe?.Invoke(command, row) is { Length: > 0 } detail ? detail : null;
            }
        });
        return menu;
    }
}
