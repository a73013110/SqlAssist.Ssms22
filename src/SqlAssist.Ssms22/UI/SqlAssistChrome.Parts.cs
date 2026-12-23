using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SqlAssist.Ssms22.UI;

/// <summary>組樣板用的零件：好幾種控制項的樣板都要的那一小段只寫在這裡。</summary>
/// <remarks>
/// 樣板以程式碼組出來，沒有 XAML 的 <c>BasedOn</c> 可以繼承；少了這一層，每一種按鈕、膠囊與勾選框
/// 都各抄一份「置中、停用淡出、選取外框」，改一處就漏一處。
/// </remarks>
internal static partial class SqlAssistChrome
{
    /// <summary>置中的內容；大多數可按的東西裡面就是這一個。</summary>
    private static FrameworkElementFactory CenteredContent(string? name = null)
    {
        var content = new FrameworkElementFactory(typeof(ContentPresenter)) { Name = name };
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        return content;
    }

    /// <summary>屬性成立時換上的那一組外觀；後宣告的觸發器蓋過先宣告的。</summary>
    private static void AddTrigger(ControlTemplate template, DependencyProperty property, params Setter[] setters)
    {
        var trigger = new Trigger { Property = property, Value = true };
        foreach (var setter in setters) trigger.Setters.Add(setter);
        template.Triggers.Add(trigger);
    }

    private static void AddTrigger(
        ControlTemplate template, DependencyProperty property, DependencyProperty target, ThemeBrush brush, string? part = null) =>
        AddTrigger(template, property, ThemeResourceSet.Setter(target, brush, part));

    /// <summary>列資料的某個屬性等於某個值時換上的那一組外觀。</summary>
    /// <param name="triggers">控制項樣板與資料樣板的觸發器集合同型別，兩種樣板都從這裡加。</param>
    private static void AddDataTrigger(TriggerCollection triggers, string path, object value, params Setter[] setters)
    {
        var trigger = new DataTrigger { Binding = new Binding(path), Value = value };
        foreach (var setter in setters) trigger.Setters.Add(setter);
        triggers.Add(trigger);
    }

    /// <summary>
    /// 可選取的一列或一顆膠囊的停駐、選取與鍵盤焦點：底色說停駐與選取，強調框說選取與焦點。
    /// </summary>
    /// <remarks>
    /// 清單列、卡片、版本時間軸與篩選膠囊共用。各寫一份時漏的都是同一種：前景沒有跟著底色換成配對色，
    /// 平常看不出來，高對比或深色選取底上才讀不到字。
    ///
    /// 選取宣告在停駐之後：兩個條件同時成立時，要看到的是選取。前景設在控制項上，
    /// 外框裡的字由繼承或樣板繫結取得，不必再對外框設一次。
    /// </remarks>
    /// <param name="frame">畫底色與框線的部位；框線平常就要佔好 1 DIP。</param>
    /// <param name="hover">停駐底色由呼叫端另外處理（例如淡入的染色層）時為 false。</param>
    private static void AddSelectableStates(ControlTemplate template, string frame, DependencyProperty selected, bool hover = true)
    {
        if (hover) AddTrigger(template, UIElement.IsMouseOverProperty, Border.BackgroundProperty, ThemeBrush.RowHover, frame);
        AddTrigger(template, UIElement.IsMouseOverProperty, Control.ForegroundProperty, ThemeBrush.SelectedForeground);
        AddTrigger(template, selected,
            ThemeResourceSet.Setter(Border.BackgroundProperty, ThemeBrush.RowSelected, frame),
            ThemeResourceSet.Setter(Border.BorderBrushProperty, ThemeBrush.AccentBorder, frame),
            ThemeResourceSet.Setter(Control.ForegroundProperty, ThemeBrush.SelectedForeground));
        AddTrigger(template, UIElement.IsKeyboardFocusWithinProperty, Border.BorderBrushProperty, ThemeBrush.AccentBorder, frame);
    }

    /// <summary>淡入淡出加一段位移；清單列的進場退場與操作層的揭露共用。位移走 RenderTransform，不改變版面尺寸。</summary>
    /// <param name="axis">位移的軸，<c>X</c> 或 <c>Y</c>；部位的 RenderTransform 必須是 <see cref="TranslateTransform"/>。</param>
    private static BeginStoryboard FadeAndSlide(string part, string axis,
        (double? From, double To) opacity, (double? From, double To) offset, TimeSpan duration, FillBehavior fill)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        var storyboard = new Storyboard { FillBehavior = fill };

        void Animate((double? From, double To) range, string path)
        {
            var animation = new DoubleAnimation { From = range.From, To = range.To, Duration = duration, EasingFunction = ease };
            Storyboard.SetTargetName(animation, part);
            Storyboard.SetTargetProperty(animation, new PropertyPath(path));
            storyboard.Children.Add(animation);
        }

        Animate(opacity, "(UIElement.Opacity)");
        Animate(offset, "(UIElement.RenderTransform).(TranslateTransform." + axis + ")");
        return new BeginStoryboard { Storyboard = storyboard };
    }

    /// <summary>停用時淡下去；放在其他觸發器之後。</summary>
    /// <param name="target">淡出的部位；null 表示整個控制項。</param>
    private static void FadeWhenDisabled(ControlTemplate template, double opacity, string? target = null)
    {
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(target is null
            ? new Setter(UIElement.OpacityProperty, opacity)
            : new Setter(UIElement.OpacityProperty, opacity, target));
        template.Triggers.Add(disabled);
    }

    /// <summary>平常看不見的外框：狀態觸發器替它上底色與框線，寬度早就佔好，出現時內容不會跳動。</summary>
    private static FrameworkElementFactory CreateStateFrame(string name)
    {
        var frame = new FrameworkElementFactory(typeof(Border)) { Name = name };
        frame.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        frame.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(InnerRadius));
        frame.SetBinding(Border.PaddingProperty, TemplatedParent(nameof(Control.Padding)));
        return frame;
    }

    /// <summary>工具列與分段開關上可點的控制項：介面字型、手形游標；焦點由樣板自己畫，不要內建的虛線。</summary>
    /// <param name="template">null 時由呼叫端另外指定樣板。</param>
    private static Style CreateClickableStyle(
        Type targetType, ControlTemplate? template, double fontSize, double minHeight, ThemeBrush foreground = ThemeBrush.ListForeground)
    {
        var style = new Style(targetType);
        if (template is not null) style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(Control.FontFamilyProperty, InterfaceFont));
        style.Setters.Add(new Setter(Control.FontSizeProperty, fontSize));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, minHeight));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        style.Setters.Add(ThemeResourceSet.Setter(Control.ForegroundProperty, foreground));
        style.Setters.Add(ClickCursorSetter());
        return style;
    }

    /// <summary>自己畫外框與焦點的清單容器：內容撐滿、用介面字型，不要內建的焦點虛線。</summary>
    private static Style CreateRowContainerStyle(ControlTemplate template, double fontSize)
    {
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.FontFamilyProperty, InterfaceFont));
        style.Setters.Add(new Setter(Control.FontSizeProperty, fontSize));
        style.Setters.Add(ThemeResourceSet.Setter(Control.ForegroundProperty, ThemeBrush.ListForeground));
        return style;
    }

    /// <summary>
    /// 核取方塊與單選鈕的樣板：14 DIP 的框，勾選時底與框換成強調色並露出記號。
    /// </summary>
    /// <remarks>
    /// 兩者只差形狀與記號。各畫一份的症狀是同一個面板裡兩種選項的尺寸與對齊差一兩個 DIP，
    /// 而那正好是看得出來卻說不出哪裡怪的差距。
    ///
    /// 不用內建的：它們跟的是 Windows 佈景主題而不是 SSMS 的，深色主題裡會露出白底。
    /// </remarks>
    /// <param name="mark">勾選才看得見的記號；名稱由這裡給。</param>
    /// <param name="compact">沒有文字：拿掉框右邊留給文字的間距。</param>
    private static ControlTemplate CreateChoiceTemplate(Type control, double radius, FrameworkElementFactory mark, bool compact = false)
    {
        var layout = new FrameworkElementFactory(typeof(StackPanel));
        layout.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        layout.SetValue(Panel.BackgroundProperty, Brushes.Transparent);

        var box = new FrameworkElementFactory(typeof(Border)) { Name = "box" };
        box.SetValue(FrameworkElement.WidthProperty, 14.0);
        box.SetValue(FrameworkElement.HeightProperty, 14.0);
        box.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        box.SetResourceReference(Border.BackgroundProperty, ThemeBrush.SegmentTrack);
        box.SetResourceReference(Border.BorderBrushProperty, ThemeBrush.Hairline);
        box.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        box.SetValue(FrameworkElement.MarginProperty, compact ? default : new Thickness(0, 0, 8, 0));
        box.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

        mark.Name = "mark";
        mark.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        box.AppendChild(mark);

        var label = new FrameworkElementFactory(typeof(ContentPresenter));
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        layout.AppendChild(box);
        layout.AppendChild(label);

        var template = new ControlTemplate(control) { VisualTree = layout };
        AddTrigger(template, UIElement.IsMouseOverProperty, Border.BorderBrushProperty, ThemeBrush.Border, "box");
        AddTrigger(template, UIElement.IsKeyboardFocusWithinProperty, Border.BorderBrushProperty, ThemeBrush.AccentBorder, "box");

        AddTrigger(template, ToggleButton.IsCheckedProperty,
            new Setter(UIElement.VisibilityProperty, Visibility.Visible, "mark"),
            ThemeResourceSet.Setter(Border.BackgroundProperty, ThemeBrush.AccentBackground, "box"),
            ThemeResourceSet.Setter(Border.BorderBrushProperty, ThemeBrush.AccentBorder, "box"));
        return template;
    }

    /// <summary>清單列上中性膠囊的外框；有沒有圖示、放幾個字由呼叫端決定。</summary>
    /// <param name="inset">左右內距。</param>
    /// <param name="nameProperty">自動化名稱讀的屬性。</param>
    private static FrameworkElementFactory CreateBadgeFrame(string name, double inset, string nameProperty)
    {
        var badge = new FrameworkElementFactory(typeof(Border)) { Name = name };
        badge.SetValue(Border.CornerRadiusProperty, new CornerRadius(PillRadius));
        badge.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        badge.SetValue(Border.PaddingProperty, new Thickness(inset, 1, inset, 1));
        badge.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0));
        badge.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        badge.SetResourceReference(Border.BackgroundProperty, ThemeBrush.BadgeBackground);
        badge.SetResourceReference(Border.BorderBrushProperty, ThemeBrush.Hairline);
        badge.SetBinding(AutomationProperties.NameProperty, new Binding(nameProperty));
        return badge;
    }

    /// <summary>膠囊裡的字；名稱是膠囊的名稱加上 <c>Text</c>，窄版降級靠它收起。</summary>
    private static FrameworkElementFactory CreateBadgeLabel(string property, string badge)
    {
        var text = BoundText(property);
        text.Name = badge + "Text";
        text.SetValue(TextBlock.FontSizeProperty, DefaultMetrics.Caption);
        text.SetResourceReference(TextBlock.ForegroundProperty, ThemeBrush.ListForeground);
        return text;
    }

    /// <summary>清單列上的單行程式碼：等寬字，底色與列分開；SQL Memory 的摘要、版本時間軸與搜尋片段共用。</summary>
    /// <remarks>
    /// 前景固定用一般文字色，不跟列的停駐／選取色走：底色不隨那兩種狀態變，跟著走的話高對比主題下
    /// 會是選取前景疊在一般底色上，讀不到字。
    /// </remarks>
    /// <param name="text">文字元素，內容已繫結好。</param>
    private static FrameworkElementFactory CreateCodeLine(FrameworkElementFactory text, double bottom = 3)
    {
        var code = new FrameworkElementFactory(typeof(Border));
        code.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        code.SetValue(Border.PaddingProperty, new Thickness(6, 2, 6, 2));
        code.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 3, 0, bottom));
        code.SetResourceReference(Border.BackgroundProperty, ThemeBrush.RowAlternate);

        text.SetValue(TextBlock.FontFamilyProperty, CodeFont);
        text.SetResourceReference(TextBlock.ForegroundProperty, ThemeBrush.ListForeground);
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
        text.SetValue(TextBlock.LineHeightProperty, 16d);
        text.SetValue(TextBlock.LineStackingStrategyProperty, LineStackingStrategy.BlockLineHeight);
        text.SetValue(FrameworkElement.MaxHeightProperty, 16d);
        code.AppendChild(text);
        return code;
    }

    /// <summary>狀態回饋的單次縮放長度；狀態回饋這一級的上限是 400 ms。</summary>
    public static readonly TimeSpan PopDuration = TimeSpan.FromMilliseconds(240);

    /// <summary>
    /// 狀態換了一種說法、或記號剛出現時的一次縮放回饋。
    /// </summary>
    /// <remarks>
    /// 走 <see cref="UIElement.RenderTransform"/>，不改版面尺寸：狀態列在頁尾，改尺寸會把主內容
    /// 推上推下。「同一狀態不重播」由呼叫端負責——這裡看不出兩次呼叫是不是同一件事。
    /// </remarks>
    /// <param name="from">起始比例。</param>
    /// <param name="overshoot">途中彈過頭的比例；null 表示直接收到 1。</param>
    /// <param name="motion">null 讀全域動畫設定；false 只停掉進行中的那一次。</param>
    public static void PlayPop(FrameworkElement element, Point origin, double from, double? overshoot = null, bool? motion = null)
    {
        if (element.RenderTransform is not ScaleTransform { IsFrozen: false } scale)
        {
            scale = new ScaleTransform(1, 1);
            element.RenderTransform = scale;
            element.RenderTransformOrigin = origin;
        }

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        if (!(motion ?? MotionEnabled)) return;

        var pop = new DoubleAnimationUsingKeyFrames { Duration = PopDuration, FillBehavior = FillBehavior.Stop };
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(from, KeyTime.FromPercent(0)));
        if (overshoot is { } peak)
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(peak, KeyTime.FromPercent(0.6), new CubicEase { EasingMode = EasingMode.EaseOut }));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1),
            new CubicEase { EasingMode = overshoot is null ? EasingMode.EaseOut : EasingMode.EaseInOut }));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    /// <summary>一段狀態文字換了說法：左緣為準輕輕放大到位。</summary>
    public static void PlayStatusPop(FrameworkElement element, bool? motion = null) =>
        PlayPop(element, new Point(0, 0.5), 0.94, motion: motion);
}
