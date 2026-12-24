using System;
using System.Collections;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using SqlAssist.Core.Matching;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 預覽裡的一張資料格：欄位、欄寬、空欄收合與搜尋篩選都跟著它的資料列走。
/// </summary>
/// <remarks>
/// 一律由 <see cref="SqlStructureGrids"/> 建立，字級、換行與搜尋字才會一起套到每一張。
/// 搜尋的索引與命中只在這裡留一份：換資料列、換看得見的欄與換搜尋字是同一件事的三個入口，
/// 由外面各自清快取的話，漏一處就是篩出上一份資料的列。
/// </remarks>
internal sealed class SqlPreviewGrid
{
    /// <summary>儲存格文字的樣式；鍵在樣板裡，換行與字級只換這幾筆資源，不重建欄。</summary>
    internal enum TextStyle
    {
        /// <summary>單行省略。</summary>
        Line,

        /// <summary>自由文字；換行開關換的是這一份。</summary>
        FreeText,

        /// <summary>整段折行，不限行數。</summary>
        Full,

        /// <summary>抬頭名稱下面的說明。</summary>
        Detail
    }

    /// <summary>吃剩餘寬度的那一欄再窄也保留的寬度；再窄就一個詞都讀不完。</summary>
    private const double FillMinimumWidth = 160;

    /// <summary>抬頭的說明最多把欄位撐到這麼寬，再長就折行：一句三十個字的說明不該讓只放一個代碼的欄佔半個視窗。</summary>
    private const double DetailWidth = 120;

    /// <summary>左右內距，加上逐字相加與實際排版之間的誤差。少這一點，剛好放得下的字會變成省略號。</summary>
    private const double ColumnPadding = 24;

    /// <summary>一欄與它的宣告，以及上一次算出來的寬度。</summary>
    private sealed class ColumnState
    {
        public ColumnState(DataGridTemplateColumn column, SqlPreviewColumn source)
        {
            Column = column;
            Source = source;
            FittedWidth = column.Width.Value;
        }

        public DataGridTemplateColumn Column { get; }

        public SqlPreviewColumn Source { get; }

        public double FittedWidth { get; private set; }

        /// <summary>使用者拖過的欄寬不再是上一次算出來的那個數字，留著不動。</summary>
        public void Fit(double width)
        {
            if (Column.Width.Value != FittedWidth) return;

            Column.Width = new DataGridLength(width);
            FittedWidth = width;
        }
    }

    private readonly SqlTextWidth _textWidth;

    // 不是靜態：裡面的 Tooltip 是控制項，只屬於建立它的執行緒。
    private readonly DataTemplate _captionTemplate = CreateCaptionTemplate();
    private readonly List<ColumnState> _columns = new();

    private SqlAssistChrome.Metrics _metrics = SqlAssistChrome.DefaultMetrics;
    private Style? _captionHeaderStyle;
    private TextMatcher? _matcher;
    private SqlDataGridText.SearchIndex? _index;
    private HashSet<object>? _hits;

    /// <param name="styles">以 <see cref="TextStyle"/> 為鍵的樣式；所有資料格共用同一份。</param>
    internal SqlPreviewGrid(ResourceDictionary styles, SqlTextWidth textWidth, ContextMenu menu)
    {
        _textWidth = textWidth;

        Control = SqlAssistChrome.CreateDataGrid(SqlAssistChrome.DefaultMetrics);
        Control.Resources.MergedDictionaries.Add(styles);

        // 外觀之外的都是這個視窗自己的行為。以儲存格為選取單位，使用者才能只拉走要的那幾欄；
        // 複製走面板自己的處理常式，不依賴內建命令的繞送。
        Control.IsReadOnly = true;
        Control.SelectionMode = DataGridSelectionMode.Extended;
        Control.SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;
        Control.ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader;
        Control.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        Control.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Control.ContextMenu = menu;

        // 列高跟著內容長，下限才是一般的列高。
        Control.RowHeight = double.NaN;
        VirtualizingPanel.SetVirtualizationMode(Control, VirtualizationMode.Recycling);
    }

    public DataGrid Control { get; }

    /// <summary>目前的資料列；還沒有內容時 null。</summary>
    public IEnumerable? Rows { get; private set; }

    /// <summary>符合搜尋字的列數；沒有搜尋字或還沒有內容時 null。</summary>
    public int? HitCount => FindHits()?.Count;

    /// <summary>換掉全部欄位，原本的資料列一併清掉；欄位由資料決定的那幾張，換一份資料就換一次。</summary>
    /// <remarks>
    /// 文字欄一律是樣板欄加 <see cref="SqlHighlightText"/>：搜尋時每一格自己標出命中。
    /// <see cref="DataGridColumn.SortMemberPath"/> 指向同一個屬性，複製、排序與空欄判斷
    /// 讀的都是它（見 <see cref="SqlDataGridText"/>）。
    /// </remarks>
    public void SetColumns(IReadOnlyList<SqlPreviewColumn> columns)
    {
        SetRows(null);
        Control.Columns.Clear();
        _columns.Clear();

        foreach (var source in columns)
        {
            var column = CreateColumn(source);
            _columns.Add(new ColumnState(column, source));
            Control.Columns.Add(column);
        }

        // 捲動位置屬於上一組欄位；留著的話，換一張表打開時停在中間的某一欄。
        (Control.Template?.FindName("DG_ScrollViewer", Control) as ScrollViewer)?.ScrollToHome();
    }

    /// <summary>
    /// 換一批資料列；空欄收合、欄寬與搜尋篩選一起照新的內容重算。
    /// </summary>
    public void SetRows(IEnumerable? rows)
    {
        Rows = rows;
        FitColumns(collapseEmpty: true);
        Control.ItemsSource = rows;
        Refresh();
    }

    /// <summary>決定哪幾欄看得見；空欄不照文字判斷的那一張用（NULL 也有字）。</summary>
    public void ShowColumns(Func<int, bool> isVisible)
    {
        for (var index = 0; index < _columns.Count; index++)
        {
            _columns[index].Column.Visibility = SqlAssistChrome.VisibleWhen(isVisible(index));
        }

        Refresh();
    }

    /// <summary>資料列沒換而文字或看得見的欄換了：搜尋照新的內容重算。</summary>
    public void Refresh()
    {
        _index = null;
        _hits = null;
        ApplyFilter();
    }

    internal void SetMatcher(TextMatcher? matcher)
    {
        _matcher = matcher;
        _hits = null;
        ApplyFilter();
    }

    internal void SetMetrics(SqlAssistChrome.Metrics metrics, Style headerStyle)
    {
        _metrics = metrics;
        Control.FontSize = metrics.Body;
        Control.MinRowHeight = metrics.RowHeight;
        Control.ColumnHeaderStyle = headerStyle;

        // 說明有的一行有的兩行，靠上對齊才看得出名稱是同一排。
        _captionHeaderStyle = new Style(headerStyle.TargetType, headerStyle);
        _captionHeaderStyle.Setters.Add(new Setter(System.Windows.Controls.Control.VerticalContentAlignmentProperty, VerticalAlignment.Top));

        foreach (var state in _columns)
        {
            if (state.Source.Caption is not null) state.Column.HeaderStyle = _captionHeaderStyle;
            if (state.Source.Template is { } template) state.Column.CellTemplate = template(metrics);
        }

        FitColumns(collapseEmpty: false);
    }

    private DataGridTemplateColumn CreateColumn(SqlPreviewColumn source)
    {
        var column = source.Read is { } read ? new SqlReaderColumn(read) : new DataGridTemplateColumn();
        column.Header = source.Caption ?? (object)source.Header;
        column.SortMemberPath = source.Path;
        column.CellTemplate = source.Template?.Invoke(_metrics) ?? CreateTextTemplate(source);
        column.Width = source.Fill ? new DataGridLength(1, DataGridLengthUnitType.Star) : DataGridLength.Auto;

        if (source.Fill) column.MinWidth = FillMinimumWidth;

        if (source.Caption is not null)
        {
            column.HeaderTemplate = _captionTemplate;
            column.HeaderStyle = _captionHeaderStyle;
        }

        return column;
    }

    private static DataTemplate CreateTextTemplate(SqlPreviewColumn source)
    {
        var text = new FrameworkElementFactory(typeof(SqlHighlightText)) { Name = "text" };
        text.SetBinding(SqlHighlightText.SourceTextProperty, new Binding(source.Path) { Mode = BindingMode.OneWay });
        text.SetResourceReference(FrameworkElement.StyleProperty,
            source.ShowsFullText ? TextStyle.Full : source.IsFreeText ? TextStyle.FreeText : TextStyle.Line);
        var template = new DataTemplate { VisualTree = text };

        if (source.DimPath is { } dim)
        {
            var trigger = new DataTrigger { Binding = new Binding(dim) { Mode = BindingMode.OneWay }, Value = true };
            trigger.Setters.Add(ThemeResourceSet.Setter(TextBlock.ForegroundProperty, ThemeBrush.DimForeground, "text"));
            template.Triggers.Add(trigger);
        }

        return template;
    }

    /// <summary>名稱，下面淡色的說明；說明放不下的由 Tooltip 補。</summary>
    private static DataTemplate CreateCaptionTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 4));
        panel.SetValue(FrameworkElement.ToolTipProperty,
            SqlAssistChrome.CreateTextToolTip(nameof(FrameworkElement.DataContext) + "." + nameof(SqlGridHeader.ToolTip)));

        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(SqlGridHeader.Name)));
        name.SetResourceReference(TextBlock.ForegroundProperty, ThemeBrush.ListForeground);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        panel.AppendChild(name);

        var detail = new FrameworkElementFactory(typeof(TextBlock)) { Name = "detail" };
        detail.SetBinding(TextBlock.TextProperty, new Binding(nameof(SqlGridHeader.Detail)));
        detail.SetResourceReference(FrameworkElement.StyleProperty, TextStyle.Detail);
        panel.AppendChild(detail);

        var template = new DataTemplate { VisualTree = panel };
        var single = new DataTrigger { Binding = new Binding(nameof(SqlGridHeader.Detail)), Value = null };
        single.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "detail"));
        template.Triggers.Add(single);
        return template;
    }

    /// <summary>
    /// 照內容算好每一欄的寬度，順便收掉整欄都空的那些。
    /// </summary>
    /// <remarks>
    /// 不用 <see cref="DataGridLength.Auto"/>：那要一格一格排出來才知道多寬，欄多的表打開要多花一倍時間，
    /// 捲到更寬的一格時整排欄位還會往右跳。不是文字的欄量不出來，留給平台。
    /// </remarks>
    private void FitColumns(bool collapseEmpty)
    {
        if (Rows is not { } rows) return;

        foreach (var state in _columns)
        {
            var source = state.Source;
            var limit = source.MaximumWidth > 0 ? source.MaximumWidth - ColumnPadding : double.PositiveInfinity;
            var isFitted = !source.Fill && source.Template is null;
            if (!isFitted && !(collapseEmpty && source.Optional)) continue;

            var content = SqlDataGridText.FindWidest(
                state.Column, rows, text => _textWidth.Measure(text, _metrics.Body, limit), limit);
            if (collapseEmpty && source.Optional) state.Column.Visibility = SqlAssistChrome.VisibleWhen(content is not 0);
            if (isFitted) state.Fit(Math.Ceiling(Math.Min(limit, Math.Max(HeaderWidth(source), content ?? 0)) + ColumnPadding));
        }
    }

    private double HeaderWidth(SqlPreviewColumn source) => Math.Max(
        _textWidth.Measure(source.Header, _metrics.ColumnHeader),
        _textWidth.Measure(source.Caption?.Detail ?? "", _metrics.ColumnHeader, DetailWidth));

    private void ApplyFilter()
    {
        var hits = FindHits();

        // 沒有篩選又設一次 null，整張表照樣重建一遍。
        if (hits is null && Control.Items.Filter is null) return;
        Control.Items.Filter = hits is null ? null : hits.Contains;
    }

    private HashSet<object>? FindHits()
    {
        if (_matcher is not { } matcher || Rows is not { } rows) return null;

        _index ??= SqlDataGridText.CreateSearchIndex(Control, rows);
        return _hits ??= _index.Match(matcher);
    }
}
