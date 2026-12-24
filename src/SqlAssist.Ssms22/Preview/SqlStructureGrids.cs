using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 結構預覽的資料格：建立、空欄收合、換行與字級。
/// </summary>
/// <remarks>
/// 每一張都登記在這裡，換行與字級一次套到全部；之後才長出來的對照表照目前的狀態建，
/// 不必由呼叫端記得補一次。選哪些列、複製什麼是面板的事，這裡只管一張表長什麼樣。
/// </remarks>
internal sealed class SqlStructureGrids
{
    /// <summary>
    /// 資料格的一欄。
    /// </summary>
    /// <remarks>
    /// 兩件事只有欄自己知道，因此寫在宣告裡而不是散在建立資料格的迴圈裡：
    ///
    /// 自由文字欄（說明、運算式、篩選條件、條件約束定義）不能讓一段兩百字的說明把它
    /// 後面的每一欄都推出視窗外。每張表最長的那一欄吃剩餘寬度（<see cref="Fill"/>），
    /// 其餘自由文字欄設寬度上限；只設上限的那一版在寬視窗裡照樣把說明截斷，而右邊
    /// 明明還空著一大片。名稱與型別不設上限——那幾欄本來就短。
    ///
    /// 有些欄整張表都是空的（沒有計算資料行、沒有掛說明、沒有篩選索引）。那一欄
    /// 仍佔著標題與內距而一個字都沒有，所以整欄收掉。
    /// </remarks>
    internal readonly struct GridColumn
    {
        /// <summary>自由文字欄的寬度上限，以預設預覽寬度（620）估的。</summary>
        public const double TextWidth = 260;

        /// <summary>抬頭第二行最寬到這裡，見 <see cref="CreateCaptionTemplate"/>。</summary>
        public const double CaptionDetailWidth = 120;

        /// <summary>吃剩餘寬度的那一欄再窄也保留的寬度；再窄就一個詞都讀不完。</summary>
        public const double FillMinimumWidth = 160;

        public GridColumn(string header, string path, double maximumWidth = 0, bool optional = false, bool fill = false)
        {
            Header = header;
            Path = path;
            MaximumWidth = maximumWidth;
            Optional = optional;
            Fill = fill;
        }

        public string Header { get; }

        public string Path { get; }

        /// <summary>0 代表不設上限。</summary>
        public double MaximumWidth { get; }

        /// <summary>這一次的資料裡整欄都是空的時候收掉。</summary>
        public bool Optional { get; }

        /// <summary>吃剩餘寬度；一張表只給最長的那一欄。</summary>
        public bool Fill { get; }

        /// <summary>抬頭上除了名稱還要寫的字；null 代表只有名稱。</summary>
        public SqlGridHeader? Caption { get; init; }

        /// <summary>
        /// 複製、搜尋與空欄判斷讀的文字；null 代表照 <see cref="Path"/> 讀資料列的屬性。
        /// </summary>
        /// <remarks>欄數由資料決定時，資料列上沒有對應的屬性可以讀。</remarks>
        public Func<object, string?>? Read { get; init; }

        /// <summary>這個路徑為真的那一格畫成淡色：寫著字，但那不是資料。</summary>
        public string? DimPath { get; init; }

        /// <summary>不管換行開關，這一欄一律折行；一格就是一份要讀完的內容。</summary>
        public bool AlwaysWrap { get; init; }

        /// <summary>會長到讀不完的那幾欄；換行開關只作用在它們身上。</summary>
        public bool IsFreeText => Fill || MaximumWidth > 0;

        public static implicit operator GridColumn((string Header, string Path) column) =>
            new(column.Header, column.Path);
    }

    private static readonly DataTemplate s_captionTemplate = CreateCaptionTemplate();

    private readonly Func<ContextMenu> _createMenu;

    private readonly List<DataGrid> _all = new();

    /// <summary>整欄都空就收掉的那些欄；每次填完資料重新判斷一次。</summary>
    private readonly HashSet<DataGridColumn> _optionalColumns = new();

    /// <summary>會長到讀不完的那幾欄；換行開關只換它們的樣板。</summary>
    private readonly Dictionary<DataGridColumn, GridColumn> _freeTextColumns = new();

    /// <summary>樣板跟著字級走的欄；字級寫在樣板裡，只能整個換掉。</summary>
    private readonly List<(DataGridTemplateColumn Column, Func<SqlAssistChrome.Metrics, DataTemplate> Template)> _scaled = new();

    /// <summary>列高一律跟著內容長的資料格。</summary>
    private readonly HashSet<DataGrid> _wrappedGrids = new();

    /// <summary>自由文字欄的兩種儲存格樣式；換行開關換的是這一份，不重建資料格。</summary>
    private readonly Style _line = CreateCellStyle(wrap: false);

    private readonly Style _wrapped = CreateCellStyle(wrap: true);

    private SqlAssistChrome.Metrics _metrics = SqlAssistChrome.DefaultMetrics;

    private Style _headerStyle = SqlAssistChrome.CreateColumnHeaderStyle(SqlAssistChrome.DefaultMetrics);

    private bool _wrap;

    public SqlStructureGrids(Func<ContextMenu> createMenu) => _createMenu = createMenu;

    public IReadOnlyList<DataGrid> All => _all;

    /// <summary>
    /// 建立唯讀資料格。
    /// </summary>
    /// <remarks>
    /// 以儲存格為選取單位，使用者才能只拉走要的那幾欄；
    /// 複製走自己的處理常式，不依賴內建命令的繞送。
    ///
    /// 文字欄一律是樣板欄加 <see cref="SqlHighlightText"/>：搜尋時每一格自己標出命中。
    /// <see cref="DataGridColumn.SortMemberPath"/> 指向同一個屬性，複製、排序與空欄判斷
    /// 讀的都是它（見 <see cref="SqlDataGridText"/>）。
    /// </remarks>
    public DataGrid Create(params GridColumn[] columns)
    {
        var grid = SqlAssistChrome.CreateDataGrid(SqlAssistChrome.DefaultMetrics);

        // 外觀之外的都是這個視窗自己的行為：以儲存格為選取單位、允許橫向捲動，
        // 以及一份自己的內容選單。
        grid.IsReadOnly = true;
        grid.SelectionMode = DataGridSelectionMode.Extended;
        grid.SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;
        grid.ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader;
        grid.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        grid.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        grid.ContextMenu = _createMenu();

        SetColumns(grid, columns);
        _all.Add(grid);
        ApplyMetrics(grid);
        return grid;
    }

    /// <summary>換掉一張資料格的全部欄位；欄位由資料決定的那一張，每換一份資料就換一次。</summary>
    public void SetColumns(DataGrid grid, IReadOnlyList<GridColumn> columns)
    {
        foreach (var column in grid.Columns)
        {
            _optionalColumns.Remove(column);
            _freeTextColumns.Remove(column);
        }

        grid.Columns.Clear();
        _wrappedGrids.Remove(grid);

        foreach (var column in columns)
        {
            grid.Columns.Add(CreateColumn(column));

            if (column.AlwaysWrap)
            {
                _wrappedGrids.Add(grid);
            }
        }
    }

    private DataGridTemplateColumn CreateColumn(GridColumn column)
    {
        var text = column.Read is { } read ? new SqlReaderColumn(read) : new DataGridTemplateColumn();
        text.Header = column.Caption ?? (object)column.Header;
        text.SortMemberPath = column.Path;
        text.CellTemplate = CreateCellTemplate(column);
        text.Width = column.Fill ? new DataGridLength(1, DataGridLengthUnitType.Star) : DataGridLength.Auto;

        if (column.Caption is not null)
        {
            text.HeaderTemplate = s_captionTemplate;
        }

        if (column.Fill)
        {
            text.MinWidth = GridColumn.FillMinimumWidth;
        }
        else if (column.MaximumWidth > 0)
        {
            text.MaxWidth = column.MaximumWidth;
        }

        if (column.IsFreeText)
        {
            _freeTextColumns.Add(text, column);
        }

        if (column.Optional)
        {
            _optionalColumns.Add(text);
        }

        return text;
    }

    private DataTemplate CreateCellTemplate(GridColumn column)
    {
        var text = new FrameworkElementFactory(typeof(SqlHighlightText)) { Name = "text" };
        text.SetBinding(SqlHighlightText.SourceTextProperty, new Binding(column.Path) { Mode = BindingMode.OneWay });
        text.SetValue(FrameworkElement.StyleProperty, column.AlwaysWrap || (_wrap && column.IsFreeText) ? _wrapped : _line);
        var template = new DataTemplate { VisualTree = text };

        if (column.DimPath is { } dim)
        {
            var trigger = new DataTrigger { Binding = new Binding(dim) { Mode = BindingMode.OneWay }, Value = true };
            trigger.Setters.Add(ThemeResourceSet.Setter(TextBlock.ForegroundProperty, ThemeBrush.DimForeground, "text"));
            template.Triggers.Add(trigger);
        }

        return template;
    }

    /// <summary>
    /// 兩行的抬頭：名稱，下面一行淡色說明。
    /// </summary>
    /// <remarks>
    /// 說明設寬度上限：抬頭也參與欄寬計算，一句三十個字的說明會把只放一個代碼的欄位撐成半個視窗。
    /// </remarks>
    private static DataTemplate CreateCaptionTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 4));
        panel.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(SqlGridHeader.ToolTip)));

        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(SqlGridHeader.Name)));
        name.SetResourceReference(TextBlock.ForegroundProperty, ThemeBrush.ListForeground);
        panel.AppendChild(name);

        var detail = new FrameworkElementFactory(typeof(TextBlock)) { Name = "detail" };
        detail.SetBinding(TextBlock.TextProperty, new Binding(nameof(SqlGridHeader.Detail)));
        detail.SetResourceReference(TextBlock.ForegroundProperty, ThemeBrush.DimForeground);
        detail.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        detail.SetValue(FrameworkElement.MaxWidthProperty, GridColumn.CaptionDetailWidth);
        panel.AppendChild(detail);

        var template = new DataTemplate { VisualTree = panel };
        var single = new DataTrigger { Binding = new Binding(nameof(SqlGridHeader.Detail)), Value = null };
        single.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "detail"));
        template.Triggers.Add(single);
        return template;
    }

    /// <summary>
    /// 儲存格文字的兩種樣式：單行省略，或整段換行。
    /// </summary>
    /// <remarks>
    /// 以共用的儲存格樣式為底（內距、垂直置中），只換斷行與 Tooltip。Tooltip 讀
    /// <see cref="SqlHighlightText.SourceText"/> 而不是 <see cref="TextBlock.Text"/>：
    /// 高亮是用 Run 組起來的，那時 Text 不是完整的一格。
    /// </remarks>
    private static Style CreateCellStyle(bool wrap)
    {
        var style = new Style(typeof(SqlHighlightText), SqlAssistChrome.CreateCellTextStyle());
        style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, wrap ? TextWrapping.Wrap : TextWrapping.NoWrap));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,
            new Binding(nameof(SqlHighlightText.SourceText)) { RelativeSource = RelativeSource.Self }));

        if (wrap)
        {
            // 換行之後一格可能好幾行；上下留一點距離，列與列之間才分得開。
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(10, 4, 10, 4)));
        }

        return style;
    }

    /// <summary>
    /// 插入一欄不是文字的欄位，例如把旗標畫成一列膠囊；整欄都空時一樣收掉。
    /// </summary>
    /// <param name="path">
    /// 同一格的純文字版本。不是為了排序才要：這一欄讀不到繫結路徑，複製與搜尋都退回這裡。
    /// </param>
    /// <param name="template">照目前的字級建儲存格樣板。</param>
    public void InsertTemplate(
        DataGrid grid, int index, string header, string path, Func<SqlAssistChrome.Metrics, DataTemplate> template)
    {
        var column = new DataGridTemplateColumn
        {
            Header = header,
            SortMemberPath = path,
            CellTemplate = template(_metrics),
            Width = DataGridLength.Auto
        };
        grid.Columns.Insert(index, column);
        _optionalColumns.Add(column);
        _scaled.Add((column, template));
    }

    /// <summary>
    /// 把這一次整欄都是空的那些欄收掉。
    /// </summary>
    /// <remarks>
    /// 只在填入之後做一次，成本落在使用者真的切過去的那一個分頁上。讀不出繫結
    /// 路徑或那個屬性時一律保留整欄——把看不懂的東西藏起來，症狀會是「資料明明
    /// 查到了卻不見了」，那比多一個空欄糟得多。
    /// </remarks>
    public void CollapseEmptyColumns(DataGrid grid, System.Collections.IEnumerable rows)
    {
        foreach (var column in grid.Columns)
        {
            if (_optionalColumns.Contains(column))
            {
                column.Visibility = SqlAssistChrome.VisibleWhen(SqlDataGridText.HasAnyValue(column, rows));
            }
        }
    }

    /// <summary>
    /// 換行開關：自由文字欄折成多行、列高跟著內容長。
    /// </summary>
    /// <remarks>
    /// 只換儲存格樣板與列高，不重建資料格：選取、捲動位置與收起的空欄都留著。
    /// 名稱與型別不跟著換行——那幾欄折起來只會讓一列變成三行而讀不出是同一列。
    /// </remarks>
    public void SetWrap(bool wrap)
    {
        _wrap = wrap;

        foreach (var column in _freeTextColumns)
        {
            ((DataGridTemplateColumn)column.Key).CellTemplate = CreateCellTemplate(column.Value);
        }

        foreach (var grid in _all)
        {
            ApplyRowHeight(grid);
        }
    }

    /// <summary>資料格的字級靠繼承傳給儲存格，欄位標題與徽章的寫在樣式與範本裡，只能整個換掉。</summary>
    public void SetMetrics(SqlAssistChrome.Metrics metrics)
    {
        _metrics = metrics;
        _headerStyle = SqlAssistChrome.CreateColumnHeaderStyle(metrics);

        foreach (var grid in _all)
        {
            ApplyMetrics(grid);
        }

        foreach (var (column, template) in _scaled)
        {
            column.CellTemplate = template(metrics);
        }
    }

    private void ApplyMetrics(DataGrid grid)
    {
        grid.FontSize = _metrics.Body;
        grid.ColumnHeaderStyle = _headerStyle;
        ApplyRowHeight(grid);
    }

    private void ApplyRowHeight(DataGrid grid)
    {
        grid.MinRowHeight = _metrics.RowHeight;
        grid.RowHeight = _wrap || _wrappedGrids.Contains(grid) ? double.NaN : _metrics.RowHeight;
    }
}
