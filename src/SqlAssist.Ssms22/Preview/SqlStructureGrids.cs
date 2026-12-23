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

        /// <summary>會長到讀不完的那幾欄；換行開關只作用在它們身上。</summary>
        public bool IsFreeText => Fill || MaximumWidth > 0;

        public static implicit operator GridColumn((string Header, string Path) column) =>
            new(column.Header, column.Path);
    }

    private readonly Func<ContextMenu> _createMenu;

    private readonly List<DataGrid> _all = new();

    /// <summary>整欄都空就收掉的那些欄；每次填完資料重新判斷一次。</summary>
    private readonly HashSet<DataGridColumn> _optionalColumns = new();

    /// <summary>會長到讀不完的那幾欄；換行開關只換它們的樣板。</summary>
    private readonly List<DataGridTemplateColumn> _freeTextColumns = new();

    /// <summary>自由文字欄的兩種儲存格樣式；換行開關換的是這一份，不重建資料格。</summary>
    private readonly Style _line = CreateCellStyle(wrap: false);

    private readonly Style _wrapped = CreateCellStyle(wrap: true);

    private SqlAssistChrome.Metrics _metrics = SqlAssistChrome.DefaultMetrics;

    private Style _headerStyle = SqlAssistChrome.CreateColumnHeaderStyle(SqlAssistChrome.DefaultMetrics);

    private DataGridTemplateColumn? _flags;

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

        foreach (var column in columns)
        {
            var text = new DataGridTemplateColumn
            {
                Header = column.Header,
                SortMemberPath = column.Path,
                CellTemplate = CreateCellTemplate(column.Path, _wrap ? _wrapped : _line),
                Width = column.Fill ? new DataGridLength(1, DataGridLengthUnitType.Star) : DataGridLength.Auto
            };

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
                _freeTextColumns.Add(text);
            }

            if (column.Optional)
            {
                _optionalColumns.Add(text);
            }

            grid.Columns.Add(text);
        }

        _all.Add(grid);
        ApplyMetrics(grid);
        return grid;
    }

    private static DataTemplate CreateCellTemplate(string path, Style style)
    {
        var text = new FrameworkElementFactory(typeof(SqlHighlightText));
        text.SetBinding(SqlHighlightText.SourceTextProperty, new Binding(path) { Mode = BindingMode.OneWay });
        text.SetValue(FrameworkElement.StyleProperty, style);
        return new DataTemplate { VisualTree = text };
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
    /// 插入把旗標畫成一列膠囊的欄。
    /// </summary>
    /// <remarks>
    /// <see cref="DataGridColumn.SortMemberPath"/> 不是為了排序才設的——這一欄不是文字欄，
    /// 複製時讀不到繫結路徑。複製的程式碼會退回這個路徑，因此它必須指向
    /// 旗標的純文字版本。
    /// </remarks>
    public void InsertFlags(DataGrid grid, int index)
    {
        _flags = new DataGridTemplateColumn
        {
            Header = PreviewText.HeaderFlags,
            SortMemberPath = nameof(SqlStructureRows.ColumnRow.Flags),
            Width = DataGridLength.Auto
        };
        grid.Columns.Insert(index, _flags);
        _optionalColumns.Add(_flags);
        ApplyFlagsTemplate();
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
            column.CellTemplate = CreateCellTemplate(column.SortMemberPath, wrap ? _wrapped : _line);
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

        ApplyFlagsTemplate();
    }

    private void ApplyFlagsTemplate()
    {
        if (_flags is not null)
        {
            _flags.CellTemplate = PreviewChrome.CreateFlagsCellTemplate(nameof(SqlStructureRows.ColumnRow.FlagList), _metrics);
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
        grid.RowHeight = _wrap ? double.NaN : _metrics.RowHeight;
    }
}
