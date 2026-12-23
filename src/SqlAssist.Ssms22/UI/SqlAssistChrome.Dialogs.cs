using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using SqlAssist.Core.Localization;

namespace SqlAssist.Ssms22.UI;

/// <summary>
/// 對話框的共用版面：分段標題、資訊列、選項列與單一頁尾。
/// </summary>
/// <remarks>
/// 標題列交給原生 Titlebar，內容由上而下是「資訊列 → 分段 → 頁尾」。每一塊只有一種做法，
/// 新對話框照著組就和既有的對話框同一個節奏，不在呼叫端各自調邊距與按鈕寬度。
/// </remarks>
internal static partial class SqlAssistChrome
{
    /// <summary>對話框的版面：由上往下幾列，其中一列吃掉剩下的高度，其餘跟著內容。</summary>
    public static Grid CreateDialogGrid(int rows, int fill)
    {
        var grid = new Grid { Margin = DialogPadding };
        for (var row = 0; row < rows; row++)
            grid.RowDefinitions.Add(new RowDefinition { Height = row == fill ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        return grid;
    }

    /// <summary>頁尾按鈕的最小寬度；「取消」與動作按鈕等寬，不因文字長短一高一低。</summary>
    public const double DialogButtonMinWidth = 80;

    /// <summary>對話框內容與視窗邊緣的距離；原生 Titlebar 之下四邊一致。</summary>
    public static readonly Thickness DialogPadding = new(16);

    /// <summary>
    /// 對話框頁尾：左側摘要或狀態吃剩餘寬度，右側動作依序排列、間距 8。
    /// </summary>
    /// <param name="leading">左側內容；沒有摘要時傳 null。</param>
    /// <param name="actions">由左到右；主要動作放最後。</param>
    public static DockPanel CreateDialogFooter(UIElement? leading, params Button[] actions) =>
        CreateDialogFooter(Array.Empty<Button>(), leading, actions);

    /// <summary>
    /// 對話框頁尾：左側附屬動作、中間狀態、右側結束動作；三組都在同一列，只有狀態吃剩餘寬度。
    /// </summary>
    /// <param name="utilities">不結束對話框的附屬動作（複製、開啟位置…），一律幽靈按鈕，由左到右。</param>
    /// <param name="leading">狀態或摘要；沒有時傳 null。</param>
    /// <param name="actions">結束對話框的動作，由左到右；主要動作放最後。</param>
    public static DockPanel CreateDialogFooter(IReadOnlyList<Button> utilities, UIElement? leading, params Button[] actions)
    {
        // 沒有狀態時結束動作就是最後一個子項；LastChildFill 開著會把它撐滿整列，按鈕跟著跑到左邊。
        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = leading is not null };
        // 視覺樹依閱讀順序加入：附屬動作 → 結束動作，Tab 才會由左到右。
        if (utilities.Count > 0) footer.Children.Add(CreateDialogButtonRow(utilities, Dock.Left));
        footer.Children.Add(CreateDialogButtonRow(actions, Dock.Right));
        if (leading is FrameworkElement element)
        {
            element.Margin = new Thickness(utilities.Count > 0 ? 16 : 0, 0, 16, 0);
            element.VerticalAlignment = VerticalAlignment.Center;
        }
        if (leading is not null) footer.Children.Add(leading);
        return footer;
    }

    private static StackPanel CreateDialogButtonRow(IReadOnlyList<Button> buttons, Dock dock)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        for (var i = 0; i < buttons.Count; i++)
        {
            buttons[i].MinWidth = Math.Max(buttons[i].MinWidth, DialogButtonMinWidth);
            buttons[i].Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0);
            row.Children.Add(buttons[i]);
        }
        DockPanel.SetDock(row, dock);
        return row;
    }

    /// <summary>檢視型對話框的關閉：唯一的主要動作，Enter 與 Esc 都是它。</summary>
    public static Button CreateCloseButton(Window dialog)
    {
        var close = CreateButton(CommonText.Close, DefaultMetrics, primary: true);
        close.IsDefault = true;
        close.IsCancel = true;
        // IsCancel 只在以對話框方式顯示時才關得掉視窗。
        close.Click += (_, _) => dialog.Close();
        return close;
    }

    /// <summary>標籤在上、欄位在下，間距 4；區塊之間的距離由呼叫端的版面決定。</summary>
    /// <param name="input">真正接受輸入的控制項；外框可能包著它，自動化名稱仍要落在輸入本身。</param>
    public static DockPanel CreateField(string label, FrameworkElement field, Control input)
    {
        var panel = new DockPanel();
        var caption = CreateLabel(label, DefaultMetrics);
        caption.Margin = new Thickness(0, 0, 0, 4);
        DockPanel.SetDock(caption, Dock.Top);
        panel.Children.Add(caption);
        panel.Children.Add(field);
        AutomationProperties.SetName(input, label);
        return panel;
    }

    /// <summary>單獨一個帶字的核取方塊；一組選項用 <see cref="CreateOptionRow"/>。</summary>
    public static CheckBox CreateCheckBox(string text, string? toolTip = null) =>
        new CheckBox
        {
            Content = text, ToolTip = toolTip, Template = CreateCheckBoxTemplate(),
            FontFamily = InterfaceFont, FontSize = DefaultMetrics.Body, Padding = default,
            VerticalAlignment = VerticalAlignment.Center, FocusVisualStyle = null
        }.WithTheme(Control.ForegroundProperty, ThemeBrush.ListForeground);

    /// <summary>蓋在內容中央的一句說明：沒有列、NULL、還沒選。不攔滑鼠，也不混進內容本身。</summary>
    public static TextBlock CreateOverlayHint(string text)
    {
        var hint = CreateHint(text, DefaultMetrics);
        hint.Margin = new Thickness(Spacing.Block);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.TextAlignment = TextAlignment.Center;
        hint.IsHitTestVisible = false;
        return hint;
    }

    /// <summary>破壞性的主要動作：靜止就是語意色淡底，文字寫明動作與數量；不得設為預設按鈕。</summary>
    public static Button CreateDangerButton(string text)
    {
        var button = CreateButton(text, DefaultMetrics, primary: true);
        button.Template = CreateButtonTemplate(primary: true, SqlActionTone.Danger);
        var style = new Style(typeof(Button));
        style.Setters.Add(ThemeResourceSet.Setter(Control.ForegroundProperty, ThemeBrush.DangerForeground));
        button.Style = style;
        return button;
    }

    /// <summary>分段：淡色小標在上、內容在下，間距 8；分段之間距離 16，第一段不留上緣。對話框與用量分頁共用。</summary>
    public static StackPanel CreateSection(string title, UIElement body, bool first = false)
    {
        var section = new StackPanel { Margin = new Thickness(0, first ? 0 : 16, 0, 0) };
        var label = CreateLabel(title, DefaultMetrics);
        label.Margin = new Thickness(0, 0, 0, 8);
        label.SetResourceReference(TextBlock.ForegroundProperty, ThemeBrush.DimForeground);
        section.Children.Add(label);
        section.Children.Add(body);
        AutomationProperties.SetName(section, title);
        return section;
    }

    /// <summary>卡片內距；主卡片與分段卡片共用，卡片內文字落在同一條左軸線。</summary>
    public static readonly Thickness CardPadding = new(12);

    /// <summary>
    /// 分段卡片：淡色小標在卡片外、內容放進一塊表面；小標內縮到卡片內文字的左軸線。
    /// </summary>
    /// <remarks>
    /// 給像儀表板那樣由多個獨立區塊組成的頁面：每塊是一張卡，不在卡片裡再套卡片。
    /// 內容只放在單一表面上時（對話框表單）仍用 <see cref="CreateSection"/>，不為每段加框。
    /// </remarks>
    public static StackPanel CreateCardSection(string title, UIElement body, bool first = false)
    {
        var card = CreateSurface(body);
        card.Padding = CardPadding;
        var section = CreateSection(title, card, first);
        // 小標與卡片內文字對齊：內距加上 1 DIP 外框。
        ((FrameworkElement)section.Children[0]).Margin = new Thickness(CardPadding.Left + 1, 0, 0, 8);
        return section;
    }

    /// <summary>內容上緣的一條提示：語意圖示＋可換行文字，極淡底色，不另立標題。</summary>
    public static Border CreateInfoBar(SqlIcon icon, string text)
    {
        var content = new DockPanel();
        var glyph = CreateIcon(icon);
        glyph.Margin = new Thickness(0, 1, 8, 0); glyph.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(glyph, Dock.Left); content.Children.Add(glyph);
        content.Children.Add(new TextBlock
        {
            Text = text, FontFamily = InterfaceFont, FontSize = DefaultMetrics.Caption, TextWrapping = TextWrapping.Wrap
        }.WithTheme(TextBlock.ForegroundProperty, ThemeBrush.ListForeground));
        var bar = new Border
        {
            Child = content, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(InnerRadius + 1),
            Padding = new Thickness(12, 8, 12, 8)
        }.WithTheme(Border.BackgroundProperty, ThemeBrush.BadgeBackground).WithTheme(Border.BorderBrushProperty, ThemeBrush.Hairline);
        AutomationProperties.SetName(bar, text);
        return bar;
    }

    /// <summary>一組選項列共用一塊表面；列與列之間靠停駐底色區分，不畫分隔線。</summary>
    public static Border CreateOptionGroup(params UIElement[] rows)
    {
        var stack = new StackPanel();
        foreach (var row in rows) stack.Children.Add(row);
        var surface = CreateSurface(stack);
        surface.Padding = new Thickness(4);
        return surface;
    }

    /// <summary>
    /// 選項列：核取方塊或單選鈕、標題與一行淡色說明；整列都能點，右側可放附屬控制項。
    /// </summary>
    /// <remarks>
    /// 說明放進按鈕的內容，點說明文字也會切換，鍵盤焦點與自動化名稱仍落在按鈕本身。
    /// 說明只有一行，被省略時從 Tooltip 讀完整內容。單選鈕整列點下去是選它，不是切換：
    /// 已經選了的那一列再點一次仍是選著。
    /// </remarks>
    /// <param name="box"><see cref="CheckBox"/> 或 <see cref="RadioButton"/>；樣板照種類換。</param>
    /// <param name="accessory">只屬於這個選項的附屬設定；呼叫端依勾選狀態決定是否啟用。</param>
    [Localizable(false)]
    public static Border CreateOptionRow(ToggleButton box, string title, string description, FrameworkElement? accessory = null)
    {
        if (box is not CheckBox and not RadioButton) throw new ArgumentException("選項列只收核取方塊或單選鈕。", nameof(box));

        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = title, FontFamily = InterfaceFont, FontSize = DefaultMetrics.Body, TextTrimming = TextTrimming.CharacterEllipsis
        }.WithTheme(TextBlock.ForegroundProperty, ThemeBrush.ListForeground));
        var detail = CreateStatusText(DefaultMetrics);
        detail.Text = description; detail.Margin = new Thickness(0, 1, 0, 0);
        text.Children.Add(detail);
        box.Content = text;
        box.Template = box is RadioButton ? CreateRadioTemplate() : CreateCheckBoxTemplate();
        box.FontFamily = InterfaceFont; box.FontSize = DefaultMetrics.Body;
        box.VerticalAlignment = VerticalAlignment.Center;
        box.FocusVisualStyle = null;
        AutomationProperties.SetName(box, title);
        AutomationProperties.SetHelpText(box, description);

        var layout = new DockPanel();
        if (accessory is not null)
        {
            accessory.Margin = new Thickness(12, 0, 0, 0);
            accessory.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(accessory, Dock.Right);
            layout.Children.Add(accessory);
        }
        layout.Children.Add(box);

        var style = new Style(typeof(Border));
        style.Setters.Add(new Setter(Border.BackgroundProperty, System.Windows.Media.Brushes.Transparent));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(ThemeResourceSet.Setter(Border.BackgroundProperty, ThemeBrush.RowHover));
        style.Triggers.Add(hover);
        var row = new Border
        {
            Child = layout, Style = style, CornerRadius = new CornerRadius(InnerRadius), Padding = new Thickness(10, 7, 10, 7)
        };
        // 列的留白也算選項的命中範圍；核取方塊與附屬控制項自己處理的點擊不重複切換。
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled || !box.IsEnabled) return;
            if (accessory is not null && e.OriginalSource is DependencyObject source && accessory.IsAncestorOf(source)) return;
            box.IsChecked = box is RadioButton || box.IsChecked != true;
            e.Handled = true;
        };
        return row;
    }

    /// <summary>
    /// 選項卡：一組並排、互斥的選擇（例如匯出格式），每張是圖示、標題與一兩行說明，選到的那一張換強調色外框與底。
    /// </summary>
    /// <remarks>
    /// 給「選的是一種東西」而不是「開一個設定」的那一題：檔案格式看圖示就認得，並排比一列一列的單選鈕
    /// 一眼看得完。選取與焦點只換筆刷、不改外框厚度，切換時版面不跳；右上角的勾讓不靠顏色也讀得出哪一張。
    /// 鍵盤與朗讀照單選鈕：方向鍵在同一組裡移動，自動化名稱是標題。
    /// </remarks>
    public static RadioButton CreateChoiceTile(RadioButton box, SqlIcon icon, string title, string description)
    {
        var glyph = CreateIcon(icon);
        glyph.Width = 32; glyph.Height = 32;
        glyph.HorizontalAlignment = HorizontalAlignment.Left;

        var check = CreateIcon(SqlIcon.Done);
        check.HorizontalAlignment = HorizontalAlignment.Right;
        check.VerticalAlignment = VerticalAlignment.Top;
        check.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(ToggleButton.IsChecked))
        {
            Source = box, Converter = new BooleanToVisibilityConverter()
        });

        var top = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(glyph);
        top.Children.Add(check);

        var content = new StackPanel();
        content.Children.Add(top);
        content.Children.Add(new TextBlock
        {
            Text = title, FontFamily = InterfaceFont, FontSize = DefaultMetrics.Body, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        }.WithTheme(TextBlock.ForegroundProperty, ThemeBrush.ListForeground));
        var detail = CreateStatusText(DefaultMetrics);
        detail.Text = description; detail.TextWrapping = TextWrapping.Wrap; detail.TextTrimming = TextTrimming.None;
        detail.Margin = new Thickness(0, 3, 0, 0);
        content.Children.Add(detail);

        box.Content = content;
        box.Template = CreateChoiceTileTemplate();
        box.FocusVisualStyle = null;
        box.Cursor = System.Windows.Input.Cursors.Hand;
        AutomationProperties.SetName(box, title);
        AutomationProperties.SetHelpText(box, description);
        return box;
    }

    private static ControlTemplate CreateChoiceTileTemplate()
    {
        var tile = new FrameworkElementFactory(typeof(Border)) { Name = "tile" };
        tile.SetValue(Border.CornerRadiusProperty, new CornerRadius(InnerRadius + 3));
        tile.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        tile.SetValue(Border.PaddingProperty, new Thickness(14, 12, 12, 14));
        tile.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        tile.SetResourceReference(Border.BackgroundProperty, ThemeBrush.ListBackground);
        tile.SetResourceReference(Border.BorderBrushProperty, ThemeBrush.Hairline);
        tile.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));

        var template = new ControlTemplate(typeof(RadioButton)) { VisualTree = tile };
        AddTrigger(template, UIElement.IsMouseOverProperty, Border.BorderBrushProperty, ThemeBrush.Border, "tile");
        AddTrigger(template, UIElement.IsKeyboardFocusedProperty, Border.BorderBrushProperty, ThemeBrush.AccentBorder, "tile");

        // 選取寫在停駐與焦點之後：同時成立時，後宣告的那一個才是畫出來的那一種。
        AddTrigger(template, ToggleButton.IsCheckedProperty,
            ThemeResourceSet.Setter(Border.BackgroundProperty, ThemeBrush.AccentBackground, "tile"),
            ThemeResourceSet.Setter(Border.BorderBrushProperty, ThemeBrush.AccentBorder, "tile"));

        FadeWhenDisabled(template, 0.5, "tile");
        return template;
    }
}
