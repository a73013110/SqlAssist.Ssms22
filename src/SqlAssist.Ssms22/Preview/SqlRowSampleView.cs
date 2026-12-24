using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using SqlAssist.Core.Localization;
using SqlAssist.Core.Sampling;
using SqlAssist.Metadata.Formatting;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Sampling;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 結構預覽的「資料」分頁：看一小批實際的資料列，用條件縮小，雙擊看完整的一筆。
/// </summary>
/// <remarks>
/// 只有使用者要了才查：切到這一頁、按下按鈕或送出條件。預覽會跟著游標一直換物件，停在這一頁時
/// 換一個就查一次，等於替他對每一張路過的表都下一次查詢。
///
/// 讀哪些列、怎麼不拖累伺服器在 <c>Metadata/Sampling</c>；這裡只管什麼時候要、要回來怎麼看。
/// 不碰 SSMS 服務：連線與開窗走 <see cref="Host"/>，例外邊界由建構子的 <c>guard</c> 給。
/// </remarks>
internal sealed class SqlRowSampleView : UserControl, IDisposable
{
    /// <summary>往右捲時最多釘住幾欄主索引鍵；再多，窄的預覽裡就沒有地方放別的欄了。</summary>
    private const int MaximumFrozenColumns = 3;

    /// <summary>畫面中央那顆按鈕按下去做什麼。</summary>
    private enum NextStep
    {
        None,

        /// <summary>還沒讀過。</summary>
        Load,

        Retry,

        SearchWhole,

        OpenQuery
    }

    /// <summary>照某一欄的原始值排；同值時照原本的次序，排序才不會每按一次就換一種。</summary>
    private sealed class RowOrder : IComparer
    {
        private readonly int _column;
        private readonly int _sign;

        public RowOrder(int column, ListSortDirection direction)
        {
            _column = column;
            _sign = direction == ListSortDirection.Ascending ? 1 : -1;
        }

        public int Compare(object left, object right)
        {
            var first = (SqlRowSampleItem)left;
            var second = (SqlRowSampleItem)right;
            var order = SqlRowSampleRow.Compare(first.Row, second.Row, _column) * _sign;
            return order != 0 ? order : first.Order.CompareTo(second.Order);
        }
    }

    private readonly SqlRowSampleHistory _history;
    private readonly Action<Action> _guard;
    private readonly SqlRowConditionBar _bar = new();
    private readonly SqlStateSurface _surface;
    private readonly SqlPreviewGrid _rows;

    /// <summary><see cref="_rows"/> 的控制項；選取、捲動與排序直接問它。</summary>
    private readonly DataGrid _grid;
    private readonly SqlRowRecordView _record;
    private readonly TextBlock _summary;
    private readonly Button _drawAgain;
    private readonly Button _searchWhole;
    private readonly Button _emptyColumns;
    private readonly Button _stop;
    private readonly Button _openQuery;

    private SqlObjectStructure? _structure;

    /// <summary>畫面已經換成 <see cref="_structure"/> 這一份了；沒切過來之前不做任何事。</summary>
    private bool _isPresented;

    /// <summary>使用者要看資料，但這一份結構還沒到齊；到齊了就讀。</summary>
    private bool _isWanted;

    private SqlRowSampleSource? _source;
    private SqlRowSample? _sample;
    private SqlRowSampleItem[] _items = Array.Empty<SqlRowSampleItem>();

    /// <summary>目前的欄位是照哪一份建的；同一張表換一批資料時留著使用者調過的欄寬。</summary>
    private SqlRowSampleSource? _columnsSource;

    private (int Column, ListSortDirection Direction)? _sort;
    private bool _showsEmptyColumns;
    private CancellationTokenSource? _loading;
    private SqlSurfaceState _state;
    private NextStep _nextStep;

    /// <param name="guard">包住每一個介面事件；這裡丟出的例外不得傳回 SSMS。</param>
    public SqlRowSampleView(SqlStructureGrids grids, SqlRowSampleHistory history, Action<Action> guard)
    {
        if (grids is null) throw new ArgumentNullException(nameof(grids));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));

        _rows = grids.Create();
        _grid = _rows.Control;
        // 一百多欄的表一次只看得到幾欄，其餘的格子不必先排版。
        _grid.EnableColumnVirtualization = true;
        _grid.Sorting += (_, args) => { args.Handled = true; _guard(() => Sort(args.Column)); };
        _grid.MouseDoubleClick += (_, args) => _guard(() => OnDoubleClick(args));
        AutomationProperties.SetName(_grid, RowPreviewText.Tab);

        _record = new SqlRowRecordView(grids) { Visibility = Visibility.Collapsed };
        _record.CloseRequested += (_, _) => _guard(() => CloseRecord(restoreFocus: true));
        _record.RecordChanged += (_, _) => RowsChanged?.Invoke(this, EventArgs.Empty);

        AddFilterCommands(_grid, canOpenRecord: true);
        AddFilterCommands(_record.Grid, canOpenRecord: false);

        var content = new Grid();
        content.Children.Add(_grid);
        content.Children.Add(_record);
        _surface = new SqlStateSurface(content);
        _surface.ActionRequested += (_, _) => _guard(TakeNextStep);

        _summary = SqlAssistChrome.CreateHint("", SqlAssistChrome.DefaultMetrics);
        _summary.TextWrapping = TextWrapping.NoWrap;
        _summary.TextTrimming = TextTrimming.CharacterEllipsis;
        _summary.VerticalAlignment = VerticalAlignment.Center;
        _summary.Margin = default;
        _drawAgain = CreateLink(RowPreviewText.DrawAgain, () => Run());
        _searchWhole = CreateLink(RowPreviewText.SearchWhole, () => Run(searchWhole: true));
        _emptyColumns = CreateLink("", ToggleEmptyColumns);
        _stop = CreateLink(RowPreviewText.Stop, Stop);

        var links = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var link in new[] { _drawAgain, _searchWhole, _emptyColumns, _stop }) links.Children.Add(link);
        var detail = new DockPanel();
        DockPanel.SetDock(links, Dock.Right);
        detail.Children.Add(links);
        detail.Children.Add(_summary);

        _bar.Detail = detail;
        _bar.Submitted += (_, _) => _guard(() => Run());
        _bar.Cleared += (_, _) => _guard(() =>
        {
            // 眼前這一批是照條件挑的才要重讀；還沒讀過時，清掉文字不等於要查。
            if (_sample is { Request.Condition.IsEmpty: false }) Run();
        });
        _bar.Edited += (_, _) => _guard(RememberCondition);

        _openQuery = SqlAssistChrome.CreateIconButton(SqlIcon.Open, RowPreviewText.OpenQuery);
        _openQuery.Focusable = false;
        _openQuery.VerticalAlignment = VerticalAlignment.Top;
        _openQuery.Margin = new Thickness(4, 1, 0, 0);
        _openQuery.Click += (_, _) => _guard(OpenQuery);

        var top = new DockPanel { Margin = new Thickness(10, 8, 10, 0) };
        DockPanel.SetDock(_openQuery, Dock.Right);
        top.Children.Add(_openQuery);
        top.Children.Add(_bar);

        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        layout.Children.Add(_surface);
        Content = layout;
        Focusable = false;
        ShowNotLoaded();
        Render();
    }

    /// <summary>眼前的列或看得見的欄換了；<see cref="HitCount"/> 跟著變。</summary>
    public event EventHandler? RowsChanged;

    /// <summary>連線與查詢視窗；建好面板之後才接上。</summary>
    public ISqlRowSampleHost? Host { get; set; }

    /// <summary>一句操作結果要寫在哪裡。</summary>
    public Action<string>? Report { get; set; }

    /// <summary>條件的輸入框；握著鍵盤時按鍵都是它的。</summary>
    public SqlRowConditionBar ConditionBar => _bar;

    /// <summary>眼前這一張資料格：清單，或單筆檢視。</summary>
    public DataGrid VisibleGrid => IsShowingRecord ? _record.Grid : _grid;

    /// <summary>眼前這一張符合搜尋字的列數；沒有搜尋字或還沒有資料時 null。</summary>
    public int? HitCount => IsShowingRecord ? _record.HitCount : _rows.HitCount;

    private bool IsShowingRecord => _record.Visibility == Visibility.Visible;

    /// <summary>
    /// 換一份結構；看得見這一頁時接著呼叫 <see cref="Present"/>。
    /// </summary>
    /// <remarks>只記下來：預覽每換一個物件都會走到這裡，而使用者多半沒有要看資料。</remarks>
    public void SetStructure(SqlObjectStructure? structure)
    {
        if (ReferenceEquals(structure, _structure)) return;

        // 先到的是只有欄位的那一份，索引到齊後再來一份；使用者在中間按過的話，不必再按一次。
        var isSameObject = structure is not null && SqlPreviewSubject.IsSameObject(_structure?.Object, structure.Object);
        _isWanted = isSameObject && (_isWanted || _loading is not null);
        CancelLoading();

        _structure = structure;
        _source = null;
        _isPresented = false;
        ClearRows();
        ShowNotLoaded();
        Render();
    }

    /// <summary>這一頁在眼前：放上記得的條件與樣本。不查資料庫，除非使用者已經要過。</summary>
    public void Present()
    {
        if (_isPresented || _structure is not { } structure) return;

        _isPresented = true;
        _bar.Reset(_history.FindCondition(structure.Object));

        if (structure.IsStructurePending)
        {
            Render();
            return;
        }

        var sample = _history.FindSample(structure);
        SetSource(sample?.Request.Source ?? new SqlRowSampleSource(structure));

        if (sample is not null) ShowSample(sample);
        else if (_isWanted) Run();
        else Render();
    }

    private void SetSource(SqlRowSampleSource source)
    {
        _source = source;
        _bar.Columns = source.Columns
            .Select(column => new SqlConditionColumn(column.Name, column.Column.Description))
            .ToArray();
        // 新開的查詢視窗是另一條連線，那裡沒有這張暫存資料表。
        _openQuery.Visibility = SqlAssistChrome.VisibleWhen(!source.IsSessionBound);
    }

    /// <summary>使用者自己切到這一頁：還沒讀過就讀。</summary>
    public void Open()
    {
        Present();
        if (_nextStep == NextStep.Load) Run();
    }

    /// <summary>不再等這一次的結果；畫面回到讀取之前的樣子。</summary>
    public void Stop()
    {
        if (_loading is null) return;

        CancelLoading();
        Render();
    }

    /// <summary>Esc 先收這一頁裡開著的東西；沒有可收的回 false，由面板接手。</summary>
    public bool HandleEscape()
    {
        if (_bar.CloseSuggestions()) return true;
        if (!IsShowingRecord) return false;

        CloseRecord(restoreFocus: true);
        return true;
    }

    public void Dispose() => CancelLoading();

    private Button CreateLink(string text, Action click)
    {
        var link = SqlAssistChrome.CreateLinkButton(text);
        link.Margin = new Thickness(12, 0, 0, 0);
        link.VerticalAlignment = VerticalAlignment.Center;
        link.Click += (_, _) => _guard(click);
        return link;
    }

    private void RememberCondition()
    {
        if (_structure is { } structure) _history.Remember(structure.Object, _bar.Text);
    }

    // ── 讀取 ──

    private void CancelLoading()
    {
        _loading?.Cancel();
        _loading = null;
    }

    private void Run(bool searchWhole = false)
    {
        if (_source is not { } source || Host is not { } host || _structure is not { } structure)
        {
            // 索引與大小還沒到齊，不知道該怎麼讀才不會拖累伺服器；到齊時 Present 會接著跑。
            _isWanted = _structure is not null;
            Render();
            return;
        }

        _isWanted = false;

        if (SqlRowCondition.TryParse(_bar.Text, out var error, inQueryWindow: source.IsSessionBound) is not { } condition)
        {
            _bar.ShowError(error);
            return;
        }

        _bar.ShowError("");
        _ = LoadAsync(host, structure, new SqlRowSampleRequest(source, condition, searchWhole));
    }

    private async Task LoadAsync(ISqlRowSampleHost host, SqlObjectStructure structure, SqlRowSampleRequest request)
    {
        CancelLoading();
        using var loading = new CancellationTokenSource();
        _loading = loading;
        Render();

        SqlRowSampleResult? result;

        try
        {
            result = await host.LoadAsync(request, loading.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            result = null;
        }

        // 等待期間使用者換了物件、按了停止或又送出一次；回來的這一份不是他現在要的。
        if (!ReferenceEquals(_loading, loading)) return;

        _loading = null;
        _guard(() => ShowResult(structure, request, result));
    }

    private void ShowResult(SqlObjectStructure structure, SqlRowSampleRequest request, SqlRowSampleResult? result)
    {
        if (result?.Sample is { } sample)
        {
            // 暫存資料表隨時會被下一次執行換掉，留著的那一份看起來會像現在的。
            if (!sample.Request.Source.IsSessionBound) _history.Remember(structure, sample);
            if (!ReferenceEquals(_source, sample.Request.Source)) SetSource(sample.Request.Source);
            ShowSample(sample);
            return;
        }

        if (result is { Failure: SqlRowSampleFailureKind.Server or SqlRowSampleFailureKind.ExpressionRefused } &&
            !request.Condition.IsEmpty)
        {
            // 多半是欄名打錯或型別轉不過去：問題在條件，說明就寫在條件下面，原本那一批留著對照。
            Render();
            _bar.ShowError(result.Message);
            return;
        }

        ClearRows();
        (_state, _nextStep) = result switch
        {
            null => (SqlSurfaceState.Unreadable(PreviewText.NoConnection, RowPreviewText.Retry), NextStep.Retry),
            { Failure: SqlRowSampleFailureKind.Denied } => (SqlSurfaceState.Denied(result.Message), NextStep.None),
            { Failure: SqlRowSampleFailureKind.Timeout } when request is { SearchWhole: true, Source.IsSessionBound: false } => (SqlSurfaceState.Unreadable(
                RowPreviewText.SearchTimedOut(Seconds(request.TimeoutSeconds)), RowPreviewText.OpenQuery), NextStep.OpenQuery),
            { Failure: SqlRowSampleFailureKind.Timeout } => (SqlSurfaceState.Unreadable(
                RowPreviewText.TimedOut(Seconds(request.TimeoutSeconds)), RowPreviewText.Retry), NextStep.Retry),
            _ => (SqlSurfaceState.Unreadable(result.Message, RowPreviewText.Retry), NextStep.Retry)
        };
        Render();
    }

    private static string Seconds(int value) => value.ToString(CultureInfo.InvariantCulture);

    private void TakeNextStep()
    {
        switch (_nextStep)
        {
            case NextStep.Load:
            case NextStep.Retry:
                Run();
                break;

            case NextStep.SearchWhole:
                Run(searchWhole: true);
                break;

            case NextStep.OpenQuery:
                OpenQuery();
                break;
        }
    }

    private void OpenQuery()
    {
        if (_structure is not { } structure || Host is not { } host) return;

        if (SqlRowCondition.TryParse(_bar.Text, out var error) is not { } condition)
        {
            _bar.ShowError(error);
            return;
        }

        if (host.OpenQuery(structure.Object, condition) is { } failure) Report?.Invoke(failure);
    }

    // ── 顯示 ──

    private void ShowNotLoaded()
    {
        _state = SqlSurfaceState.Empty(RowPreviewText.NotLoaded, RowPreviewText.NotLoadedDetail, RowPreviewText.Load);
        _nextStep = NextStep.Load;
    }

    private void ShowSample(SqlRowSample sample)
    {
        CloseRecord(restoreFocus: false);
        _sample = sample;
        _items = sample.Rows.Select((row, order) => new SqlRowSampleItem(row, order, sample.Columns.Count)).ToArray();

        if (!sample.Request.Source.HasSameShape(_columnsSource))
        {
            _columnsSource = sample.Request.Source;
            _sort = null;
            _showsEmptyColumns = false;
            _rows.SetColumns(CreateColumns(sample.Columns));
            _grid.FrozenColumnCount = Math.Min(MaximumFrozenColumns, sample.Request.Source.KeyColumnCount);
        }

        ApplyEmptyColumns();
        _rows.SetRows(_items.Length > 0 ? _items : null);
        ApplySort();

        (_state, _nextStep) = _items.Length > 0 ? (SqlSurfaceState.None, NextStep.None)
            : sample.CanSearchWhole ? (SqlSurfaceState.Empty(RowPreviewText.NoMatchesInSample,
                RowPreviewText.NoMatchesInSampleDetail, RowPreviewText.SearchWhole), NextStep.SearchWhole)
            : (SqlSurfaceState.Empty(sample.Request.Condition.IsEmpty ? RowPreviewText.NoRows : RowPreviewText.NoMatches), NextStep.None);
        Render();
        RowsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearRows()
    {
        CloseRecord(restoreFocus: false);
        _sample = null;
        if (_items.Length == 0) return;

        _items = Array.Empty<SqlRowSampleItem>();
        _rows.SetRows(null);
        RowsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static IReadOnlyList<SqlPreviewColumn> CreateColumns(IReadOnlyList<SqlRowSampleColumn> columns) =>
        columns.Select((column, index) =>
        {
            var info = column.Column;
            var toolTip = string.Join("\n", new[] { info.Name, info.DataType, info.Description }
                .Where(text => !string.IsNullOrWhiteSpace(text)));
            var path = "[" + index.ToString(CultureInfo.InvariantCulture) + "].";

            return new SqlPreviewColumn(info.Name, path + nameof(SqlRowSampleCell.Line), SqlPreviewColumn.TextWidth)
            {
                Caption = new SqlGridHeader(info.Name, SqlDescriptionText.Collapse(info.Description), toolTip),
                DimPath = path + nameof(SqlRowSampleCell.IsNull),
                Read = item => ((SqlRowSampleItem)item)[index].Text
            };
        }).ToArray();

    private void Render()
    {
        var isLoading = _loading is not null || (_isWanted && _source is null);
        _surface.State = isLoading ? SqlSurfaceState.Loading : _state;

        // 還沒有這張表的資料時，抬頭是上一張表的。
        _grid.HeadersVisibility = _sample is null ? DataGridHeadersVisibility.None : DataGridHeadersVisibility.Column;

        var sample = isLoading ? null : _sample;
        var emptyColumns = CountEmptyColumns(sample);
        // 一列都沒有時，畫面中央已經說了。
        _summary.Text = isLoading ? CommonText.Loading : sample is { Rows.Count: > 0 } ? sample.Summary : "";
        _summary.ToolTip = sample is null ? null : RowPreviewText.UncommittedNote;
        _stop.Visibility = SqlAssistChrome.VisibleWhen(_loading is not null);
        _drawAgain.Visibility = SqlAssistChrome.VisibleWhen(sample is { CanDrawAgain: true });
        // 一列都沒有時，同一件事已經是畫面中央的按鈕。
        _searchWhole.Visibility = SqlAssistChrome.VisibleWhen(sample is { CanSearchWhole: true, Rows.Count: > 0 });
        _emptyColumns.Visibility = SqlAssistChrome.VisibleWhen(emptyColumns > 0 && !IsShowingRecord);
        _emptyColumns.Content = _showsEmptyColumns
            ? RowPreviewText.HideEmptyColumns(emptyColumns)
            : RowPreviewText.ShowEmptyColumns(emptyColumns);
        AutomationProperties.SetName(_emptyColumns, (string)_emptyColumns.Content);
    }

    // ── 欄位 ──

    private static int CountEmptyColumns(SqlRowSample? sample) =>
        sample is null ? 0 : Enumerable.Range(0, sample.Columns.Count).Count(sample.IsEmptyColumn);

    /// <summary>這一批裡整欄沒有值的先收起來：髒資料多的表，一半的欄位都是空的。</summary>
    private void ApplyEmptyColumns()
    {
        if (_sample is not { } sample) return;

        _rows.ShowColumns(index => _showsEmptyColumns || !sample.IsEmptyColumn(index));
    }

    private void ToggleEmptyColumns()
    {
        _showsEmptyColumns = !_showsEmptyColumns;
        ApplyEmptyColumns();
        Render();
        RowsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>點抬頭：升冪、降冪、回到原本的次序。只排眼前這一批，不重新查詢。</summary>
    private void Sort(DataGridColumn column)
    {
        var index = _grid.Columns.IndexOf(column);

        _sort = _sort is { } sort && sort.Column == index
            ? sort.Direction == ListSortDirection.Ascending ? (index, ListSortDirection.Descending) : null
            : (index, ListSortDirection.Ascending);
        ApplySort();
    }

    private void ApplySort()
    {
        foreach (var column in _grid.Columns) column.SortDirection = null;

        // 照原始值排；照文字排的話 100 會在 20 前面。
        var view = (ListCollectionView)CollectionViewSource.GetDefaultView(_items);
        view.CustomSort = _sort is { } sort ? new RowOrder(sort.Column, sort.Direction) : null;
        if (_sort is { } current) _grid.Columns[current.Column].SortDirection = current.Direction;
    }

    // ── 單筆與右鍵 ──

    private void OnDoubleClick(MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Left || FindCell(args.OriginalSource) is not { } cell) return;

        args.Handled = true;
        OpenRecord(cell.Item);
    }

    private void OpenRecord(object item)
    {
        if (_sample is not { } sample || item is not SqlRowSampleItem current) return;

        var visible = _grid.Items.OfType<SqlRowSampleItem>().ToArray();
        _record.Visibility = Visibility.Visible;
        _grid.Visibility = Visibility.Collapsed;
        _record.Show(sample.Columns, visible, Math.Max(0, Array.IndexOf(visible, current)));
        Render();
        _record.Grid.Focus();
    }

    private void CloseRecord(bool restoreFocus)
    {
        if (!IsShowingRecord) return;

        _record.Visibility = Visibility.Collapsed;
        _grid.Visibility = Visibility.Visible;
        Render();
        // 分頁上的命中數跟著眼前這一張走。
        RowsChanged?.Invoke(this, EventArgs.Empty);

        if (!restoreFocus || _record.Current is not { } current) return;

        // 看過下一筆再回來時，清單停在最後看的那一筆，不是當初打開的那一筆。
        var column = _grid.CurrentCell.Column ?? _grid.Columns.FirstOrDefault(item => item.Visibility == Visibility.Visible);
        if (column is not null) Select(_grid, new DataGridCellInfo(current, column));
        _grid.ScrollIntoView(current);
        _grid.Focus();
    }

    private static void Select(DataGrid grid, DataGridCellInfo cell)
    {
        if (!grid.SelectedCells.Contains(cell))
        {
            grid.UnselectAllCells();
            grid.SelectedCells.Add(cell);
        }

        grid.CurrentCell = cell;
    }

    private static DataGridCellInfo? FindCell(object source) =>
        SqlAssistChrome.FindAncestor<DataGridCell>(source as DependencyObject) is { } cell ? new DataGridCellInfo(cell) : null;

    /// <summary>在資料格原本的選單最上面加上「只看」「排除」；清單與單筆檢視都有。</summary>
    private void AddFilterCommands(DataGrid grid, bool canOpenRecord)
    {
        (SqlRowSampleItem Item, int Column)? target = null;

        var onlyThis = CreateFilterItem(RowPreviewText.MenuOnlyThis, exclude: false);
        var exclude = CreateFilterItem(RowPreviewText.MenuExclude, exclude: true);
        var items = new List<Control> { onlyThis, exclude };

        if (canOpenRecord)
        {
            items.Add(SqlAssistChrome.CreateMenuItem(RowPreviewText.MenuOpenRecord, () => _guard(() =>
            {
                if (target is { } cell) OpenRecord(cell.Item);
            })));
        }

        items.Add(new Separator());
        for (var index = 0; index < items.Count; index++) grid.ContextMenu!.Items.Insert(index, items[index]);

        grid.ContextMenuOpening += (_, args) => _guard(() =>
        {
            // 鍵盤的選單鍵沒有滑鼠位置，作用在目前那一格。
            var cell = args.CursorLeft < 0 && args.CursorTop < 0
                ? grid.CurrentCell is { IsValid: true } current ? current : (DataGridCellInfo?)null
                : FindCell(args.OriginalSource);
            if (cell is { } found) Select(grid, found);

            target = cell is { } info ? FindTarget(grid, info) : null;
            foreach (var item in items) item.IsEnabled = target is not null;
            UpdateFilterItem(onlyThis, exclude: false);
            UpdateFilterItem(exclude, exclude: true);
        });

        MenuItem CreateFilterItem(string header, bool exclude) =>
            SqlAssistChrome.CreateMenuItem(header, () => _guard(() =>
            {
                if (ConditionFor(target, exclude) is not { } condition) return;
                _bar.Append(condition);
                Run();
            }));

        void UpdateFilterItem(MenuItem item, bool exclude)
        {
            var condition = ConditionFor(target, exclude);
            item.IsEnabled = condition is not null;
            item.ToolTip = condition ?? (target is null ? null : RowPreviewText.MenuCannotFilter);
            ToolTipService.SetShowOnDisabled(item, true);
        }
    }

    private string? ConditionFor((SqlRowSampleItem Item, int Column)? target, bool exclude) =>
        target is { } cell && _sample is { } sample
            ? sample.Columns[cell.Column].BuildCondition(cell.Item.Row.Value(cell.Column), exclude)
            : null;

    private static (SqlRowSampleItem Item, int Column)? FindTarget(DataGrid grid, DataGridCellInfo cell) => cell.Item switch
    {
        SqlRowSampleItem item => (item, grid.Columns.IndexOf(cell.Column)),
        SqlRowRecordView.Field field => (field.Item, field.Index),
        _ => null
    };
}
