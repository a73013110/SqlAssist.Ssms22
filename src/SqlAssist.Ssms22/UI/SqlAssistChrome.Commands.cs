using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace SqlAssist.Ssms22.UI;

/// <summary>由 <see cref="SqlRowCommand"/> 建出來的按鈕：列上的圖示鈕與工具列按鈕；快捷選單在 <c>SqlAssistChrome.Menus.cs</c>。</summary>
internal static partial class SqlAssistChrome
{
    /// <summary>快捷選單的一個命令。</summary>
    /// <param name="click">例外由呼叫端的使用者動作邊界接住；選單自己不吞也不回報。</param>
    public static MenuItem CreateMenuItem(string header, Action click, SqlIcon? icon = null, string? toolTip = null)
    {
        var item = new MenuItem { Header = header, ToolTip = toolTip };
        if (icon is { } glyph) item.Icon = CreateIcon(glyph);
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>
    /// 預覽或面板工具列上的一顆列操作；名稱、提示與可用性繫結在 <c>DataContext</c> 那一列上，與清單列讀同一組屬性。
    /// </summary>
    public static Button CreateCommandButton(SqlRowCommand command, Action click)
    {
        var label = command.Label;
        var button = CreateIconButton(command.Icon, label, command.Tone);
        button.Tag = command.Tag;
        if (command.IsPrimary) button.Template = CreatePrimaryButtonTemplate();
        if (command.LabelPath is { } labelPath)
            button.SetBinding(AutomationProperties.NameProperty, new Binding(labelPath) { FallbackValue = label });
        if ((command.ToolTipPath ?? command.LabelPath) is { } toolTipPath)
            button.SetBinding(FrameworkElement.ToolTipProperty, new Binding(toolTipPath) { FallbackValue = label });
        if (command.AvailabilityPath is { } availability)
        {
            button.SetBinding(UIElement.IsEnabledProperty, new Binding(availability) { FallbackValue = false });
            ToolTipService.SetShowOnDisabled(button, true);
        }

        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>
    /// 在清單列的操作那一排接上一顆；卡片、搜尋結果列與版本時間軸共用尺寸、色調與前景跟隨規則。
    /// </summary>
    /// <param name="narrow">窄版的觸發器；給了就讓非主要動作在窄版收起。</param>
    /// <returns>按鈕本身，名稱是 <c>action</c> 加上操作；呼叫端可以再依名稱收起。</returns>
    internal static FrameworkElementFactory AppendRowAction(FrameworkElementFactory actions, SqlRowCommand command, DataTrigger? narrow = null)
    {
        var name = "action" + command.Tag;
        // 與前一組隔開（破壞性操作、會產生新版本的操作）：先接一條分隔線再接按鈕。
        if (command.IsSeparated) actions.AppendChild(CreateRowActionDivider(name));
        var button = CreateRowActionButton(name, command.Icon, command.Label, command.Tone);
        button.SetValue(FrameworkElement.TagProperty, command.Tag);
        if (command.LabelPath is { } label) button.SetBinding(AutomationProperties.NameProperty, new Binding(label));
        if ((command.ToolTipPath ?? command.LabelPath) is { } toolTip) button.SetBinding(FrameworkElement.ToolTipProperty, new Binding(toolTip));
        if (command.AvailabilityPath is { } availability)
        {
            button.SetBinding(UIElement.IsEnabledProperty, new Binding(availability));
            // 變灰的那一顆更需要提示：為什麼做不到就寫在那裡。
            button.SetValue(ToolTipService.ShowOnDisabledProperty, true);
        }

        if (narrow is not null && !command.IsPrimary)
            narrow.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, name));
        actions.AppendChild(button);
        return button;
    }

    /// <summary>單選的選單（排序）：每一項帶著自己的值，打勾的是目前那一個。</summary>
    /// <remarks>勾選在 <see cref="OpenChoices"/> 才寫：平台按下去就先切換勾選，選了目前那一項會變成一個都沒勾。</remarks>
    public static void FillChoices<TValue>(ContextMenu menu, IEnumerable<(TValue Value, string Label, SqlIcon Icon)> choices, Action<TValue> pick)
    {
        menu.Items.Clear();
        foreach (var (value, label, icon) in choices)
        {
            var item = new MenuItem { Header = label, IsCheckable = true, Tag = value, Icon = CreateIcon(icon) };
            item.Click += (_, _) => pick(value);
            menu.Items.Add(item);
        }
    }

    /// <summary>
    /// 在按鈕旁邊打開 <see cref="FillChoices"/> 建的選單，照 <paramref name="current"/> 打勾；選單開著時再按一次是收起來。
    /// </summary>
    public static void OpenChoices(ContextMenu menu, ButtonBase anchor, object? current)
    {
        if (SqlPopupToggle.ClosedByThisPress(anchor, menu)) return;
        foreach (MenuItem item in menu.Items) item.IsChecked = Equals(item.Tag, current);
        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }
}
