using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using SqlAssist.Core.Matching;
using SqlAssist.Core.Scripting;

namespace SqlAssist.Ssms22.UI;

/// <summary>
/// 一行文字，命中的區段換底色；搜尋結果的名稱與片段共用。
/// </summary>
/// <remarks>
/// 做成控制項而不是在資料列上組好 <see cref="Inline"/> 交出來，是因為清單是 recycling 虛擬化：
/// 容器會被換給另一列，而 <see cref="Inline"/> 只能掛在一棵視覺樹上。以相依屬性繫結，
/// 換列時重建 Run，換主題時只換資源，兩件事都不必重建控制項。
///
/// 高亮換的是底色、字色與字重，不改字級與邊界：改了尺寸的話，同一列在命中與不命中之間會跳動。
/// 色票是命中自己那一組（<see cref="ThemeBrush.MatchBackground"/>），不是強調底——理由見
/// <c>docs/search-highlight.md</c> 的視覺契約。這一列沒有「第幾處」那個狀態，所以只有第一級：
/// 導覽走的是定義全文的位置，與名稱、資料行這幾段不是同一組座標。
///
/// 區段有兩個來源：清單列自己算好交進來（<see cref="Spans"/>），或整塊內容共用一個
/// 比對器（<see cref="MatcherProperty"/>，設在容器上往下繼承），例如資料格的每一格。
/// 後者讓資料列不必為了高亮多帶一份每欄的區段，換搜尋字也只是換一個值。
/// </remarks>
internal sealed class SqlHighlightText : TextBlock
{
    /// <summary>
    /// 整塊內容共用的比對器；沒有自己的 <see cref="Spans"/> 時，每一格拿它找自己的命中。
    /// </summary>
    public static readonly DependencyProperty MatcherProperty = DependencyProperty.RegisterAttached(
        "Matcher", typeof(TextMatcher), typeof(SqlHighlightText),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, OnMatcherChanged));

    public static readonly DependencyProperty SourceTextProperty = DependencyProperty.Register(
        nameof(SourceText), typeof(string), typeof(SqlHighlightText),
        new PropertyMetadata("", OnContentChanged, (_, value) => value ?? ""));

    public static readonly DependencyProperty SpansProperty = DependencyProperty.Register(
        nameof(Spans), typeof(IReadOnlyList<MatchSpan>), typeof(SqlHighlightText),
        new PropertyMetadata(null, OnContentChanged));

    public static readonly DependencyProperty MaximumLengthProperty = DependencyProperty.Register(
        nameof(MaximumLength), typeof(int), typeof(SqlHighlightText),
        new PropertyMetadata(0, OnContentChanged));

    public static readonly DependencyProperty MarksLineBreaksProperty = DependencyProperty.Register(
        nameof(MarksLineBreaks), typeof(bool), typeof(SqlHighlightText),
        new PropertyMetadata(false, OnContentChanged));

    // 單行省略寫成這個型別的預設值而不是建構子裡的本地值：本地值的優先權高過樣式，
    // 資料格的換行樣式會整個失效，症狀是開了換行列只變高、長字照樣被省略。
    static SqlHighlightText() =>
        TextTrimmingProperty.OverrideMetadata(typeof(SqlHighlightText),
            new FrameworkPropertyMetadata(TextTrimming.CharacterEllipsis));

    /// <summary>要顯示的整段文字，繫結給 null 時當成空字串；<see cref="TextBlock.Text"/> 由這裡與 <see cref="Spans"/> 一起算出來。</summary>
    public string SourceText
    {
        get => (string)GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    /// <summary>要高亮的區段，索引落在 <see cref="SourceText"/> 上；落在範圍外的整段忽略。</summary>
    public IReadOnlyList<MatchSpan>? Spans
    {
        get => (IReadOnlyList<MatchSpan>?)GetValue(SpansProperty);
        set => SetValue(SpansProperty, value);
    }

    /// <summary>
    /// 最多排幾個字，超過就截斷並以省略號收尾；0 是不限。
    /// </summary>
    /// <remarks>
    /// 限制高度省不下排版：折行時 WPF 照樣把看不見的那些行全部排完，一格一萬多字就要十幾毫秒，
    /// 一頁二十幾列一起算就是看得出來的停頓。全文仍在 <see cref="SourceText"/>。
    /// </remarks>
    public int MaximumLength
    {
        get => (int)GetValue(MaximumLengthProperty);
        set => SetValue(MaximumLengthProperty, value);
    }

    /// <summary>
    /// 收成一段，換行的位置標上 <see cref="LineBreaks.Mark"/>；限制行數的地方都要開。
    /// </summary>
    /// <remarks>
    /// 平台只在一段文字放不下時補省略號，原文自己的換行不算：後面幾行被高度切掉時什麼記號都沒有，
    /// 看的人以為那一格就只有第一行。收成一段之後，沒顯示完的一律以省略號收尾。
    /// </remarks>
    public bool MarksLineBreaks
    {
        get => (bool)GetValue(MarksLineBreaksProperty);
        set => SetValue(MarksLineBreaksProperty, value);
    }

    public static TextMatcher? GetMatcher(DependencyObject element) => (TextMatcher?)element.GetValue(MatcherProperty);

    public static void SetMatcher(DependencyObject element, TextMatcher? value) => element.SetValue(MatcherProperty, value);

    private static void OnContentChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((SqlHighlightText)sender).Rebuild();

    // 繼承的值會通知整棵子樹的每一個元素，只有這個型別需要重畫。
    private static void OnMatcherChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is SqlHighlightText text) text.Rebuild();
    }

    private static string Shorten(string text, int maximum)
    {
        if (maximum <= 0 || text.Length <= maximum) return text;

        // 不從一對 surrogate 中間切開，否則最後一個字變成亂碼。
        return text.Substring(0, char.IsHighSurrogate(text[maximum - 1]) ? maximum - 1 : maximum) + "…";
    }

    private void Rebuild()
    {
        var text = Shorten(SourceText, MaximumLength);
        var spans = Spans ?? (GetMatcher(this) is { } matcher ? MatchHighlights.Locate(matcher, text).Spans : null);

        // 命中先對著原文找，再換記號：長度不變，區段照樣對得上。
        if (MarksLineBreaks) text = LineBreaks.MarkAll(text);

        Inlines.Clear();

        // 一律只動 Inlines，不設 Text：兩者是同一份內容的兩個入口，設了 Text 會把剛加進去的
        // Run 全部丟掉，而症狀是高亮時有時無。
        if (spans is null || spans.Count == 0)
        {
            if (text.Length != 0) Inlines.Add(new Run(text));
            return;
        }

        var at = 0;

        foreach (var span in spans)
        {
            if (span.Start < at || span.End > text.Length) continue;
            if (span.Start > at) Inlines.Add(new Run(text.Substring(at, span.Start - at)));

            var hit = new Run(text.Substring(span.Start, span.Length)) { FontWeight = FontWeights.SemiBold };
            hit.SetResourceReference(TextElement.BackgroundProperty, ThemeBrush.MatchBackground);
            // 底色換了就配前景：只換底的那一版在深色主題上字會沉進去，而字重撐不住這個差別。
            hit.SetResourceReference(TextElement.ForegroundProperty, ThemeBrush.MatchForeground);
            Inlines.Add(hit);
            at = span.End;
        }

        if (at < text.Length) Inlines.Add(new Run(text.Substring(at)));
    }
}
