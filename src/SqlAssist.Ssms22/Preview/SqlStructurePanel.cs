using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Text.Editor;
using SqlAssist.Core.Completion;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Localization;
using SqlAssist.Core.Matching;
using SqlAssist.Core.Notifications;
using SqlAssist.Core.Snippets;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Sampling;
using SqlAssist.Ssms22.Editor;
using SqlAssist.Ssms22.Settings;
using SqlAssist.Ssms22.UI;
using static SqlAssist.Ssms22.Preview.SqlStructureRows;
using GridColumn = SqlAssist.Ssms22.Preview.SqlStructureGrids.GridColumn;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 結構預覽的內容：抬頭、分頁、搜尋與複製。
/// </summary>
/// <remarks>
/// 浮在編輯器上的預覽（外殼是 <see cref="PreviewSurface"/>）與停靠的工具視窗
/// （<see cref="SqlStructureToolWindow"/>）用的是同一份；圓角、柔影、握把、進出場與
/// 「這扇窗怎麼收」都屬於宿主，這裡一概不知道。
///
/// 所有分頁都是一般的 WPF 控制項，選取、複製與焦點都是原生行為。
/// 這一點是刻意的：內嵌真正的編輯器雖然可以拿到免費的語法著色，
/// 但它會把鍵盤焦點搬進另一個呈現來源，編輯器因此判定自己失去聚合焦點，
/// 整個浮動視窗會在使用者點下去的那一刻被平台收掉。
/// 著色改由共用的 <see cref="SqlReadOnlyViewer"/> 自己排，顏色仍向編輯器借。
///
/// 複製一律走明確的處理常式與標題列按鈕，不依賴
/// <see cref="ApplicationCommands.Copy"/> 的繞送：浮動視窗裡的鍵盤焦點
/// 未必落在預期的元素上，命令繞送不到就會變成「選得起來但複製不了」。
/// </remarks>
internal sealed class SqlStructurePanel : UserControl, IShellKeyTarget, IDisposable
{
    /// <summary>
    /// 一張內建對照表的分頁。
    /// </summary>
    /// <remarks>
    /// 重複使用而不是每次顯示都建一組新的：建立資料格會連帶建立一份內容選單，
    /// 而那份選單會被登記到 <c>_contextMenus</c> 裡跟著視窗一輩子。
    /// 欄位標題與可見性每次重設，欄數上限是四。
    /// </remarks>
    private sealed class ReferenceTab
    {
        public ReferenceTab(TabItem item, SqlTabHeader header, DataGrid grid)
        {
            Item = item;
            Header = header;
            Grid = grid;
        }

        public TabItem Item { get; }

        public SqlTabHeader Header { get; }

        public DataGrid Grid { get; }
    }

    /// <summary>
    /// 手上就有的一份說明：內建名稱或片段。
    /// </summary>
    /// <remarks>
    /// 兩者畫法一樣——名稱、種類、寫法、用途、一份 SQL 與幾張對照表——只差來源。各寫一支
    /// 的話，收掉對照表、換回指令碼標題與複製訊息這幾處都要各長一份，漏一份的症狀是畫面
    /// 停在上一種內容的樣子。
    /// </remarks>
    private sealed class DocumentView
    {
        public DocumentView(
            string title,
            SuggestionKind kind,
            string kindName,
            string signature,
            string summary,
            string sql,
            string sqlLabel,
            IReadOnlyList<SqlBuiltInReference> references,
            string copiedMessage)
        {
            Title = title;
            Kind = kind;
            KindName = kindName;
            Signature = signature;
            Summary = summary;
            Sql = sql;
            SqlLabel = sqlLabel;
            References = references;
            CopiedMessage = copiedMessage;
        }

        public string Title { get; }

        /// <summary>圖示；與建議清單、滑鼠停留提示同一份對照。</summary>
        public SuggestionKind Kind { get; }

        public string KindName { get; }

        public string Signature { get; }

        public string Summary { get; }

        public string Sql { get; }

        /// <summary>SQL 那一頁的標籤：內建名稱是範例，片段是指令碼。</summary>
        public string SqlLabel { get; }

        public IReadOnlyList<SqlBuiltInReference> References { get; }

        /// <summary>沒有選取時按複製，狀態列說複製了什麼。</summary>
        public string CopiedMessage { get; }
    }

    /// <summary>
    /// 一個資料格分頁的完整宣告。
    /// </summary>
    /// <remarks>
    /// 可見性、內容與「這一頁要不要等第四層」寫在同一個地方。分散成三段
    /// if-else 的症狀是新增一個分頁時漏掉其中一段——漏可見性是空分頁留在畫面上，
    /// 漏填入是切過去一片空白，而兩者都不會編譯失敗。
    ///
    /// 數量與資料列分成兩個委派：可見性與分頁上的數字在每一次換物件時都要問，
    /// 而資料列只有使用者真的切過去（或搜尋要數命中）才建。
    /// </remarks>
    private sealed class GridTab
    {
        public GridTab(
            string header,
            SqlIcon icon,
            DataGrid grid,
            bool requiresStructure,
            Func<SqlObjectStructure, int> count,
            Func<SqlObjectStructure, System.Collections.IEnumerable> rows)
        {
            Header = new SqlTabHeader(header, icon);
            Item = SqlAssistChrome.CreateTab(Header, grid);
            Grid = grid;
            RequiresStructure = requiresStructure;
            Count = count;
            Rows = rows;
        }

        public TabItem Item { get; }

        public SqlTabHeader Header { get; }

        public DataGrid Grid { get; }

        /// <summary>第四層還沒到齊時，空清單不是答案而是「還沒問到」。</summary>
        public bool RequiresStructure { get; }

        public Func<SqlObjectStructure, int> Count { get; }

        public Func<SqlObjectStructure, System.Collections.IEnumerable> Rows { get; }
    }

    /// <summary>
    /// 分頁列右側工具的字級。
    /// </summary>
    /// <remarks>
    /// 刻意不跟著「預覽視窗的字級」那個設定走：那個設定調的是內容的可讀性，
    /// 工具是視窗外框的一部分，跟著放大只會把分頁擠掉。
    /// </remarks>
    private static readonly SqlAssistChrome.Metrics ToolMetrics = new(12);

    /// <summary>搜尋框的寬度；夠打一個欄名，又不把分頁擠出這一列。</summary>
    private const double SearchWidth = 168;

    private readonly SqlStructureHeader _header = new();
    private readonly SqlStructureGrids _grids;
    private readonly TextBlock _status;
    private readonly TabControl _tabs;

    /// <summary>資料格分頁，順序就是畫面上的順序。</summary>
    private readonly GridTab[] _gridTabs;

    private readonly SqlTabHeader _rowsHeader;
    private readonly TabItem _rowsTab;
    private readonly SqlRowSampleView _rowSample;

    /// <summary>條件列的著色資源；它不碰 SSMS 服務，由這裡掛上。</summary>
    private readonly SqlScriptTheme _conditionTheme;

    private readonly TabItem _scriptTab;
    private readonly SqlTabHeader _scriptHeader;
    private readonly SqlReadOnlyViewer _script;
    private readonly SqlMatchNavigation _scriptMatches;
    private readonly StackPanel _scriptNavigation;
    private readonly TextBox _search;
    private readonly Border _searchBar;
    private readonly Button _clearSearch;
    private readonly ToggleButton _wrap;
    private readonly DelayedAction _searchDelay;

    /// <summary>最近一個握著鍵盤的輸入框，以及它所在的那一塊。</summary>
    private (UIElement Scope, IInputElement Input) _keyInput;

    /// <summary>目前套用的字級；相同就不重建樣式。</summary>
    private double _fontSize;

    private int _openContextMenuCount;

    /// <summary>已經填過內容的分頁；換了物件就整批清掉。</summary>
    private readonly HashSet<TabItem> _populated = new();

    /// <summary>已經建好的資料列；填入與搜尋數命中共用，換了物件就整批清掉。</summary>
    private readonly Dictionary<GridTab, System.Collections.IEnumerable> _rows = new();

    /// <summary>每張資料格看得見的欄的文字；每打一個字只比對字串，換了物件就整批清掉。</summary>
    private readonly Dictionary<DataGrid, SqlDataGridText.SearchIndex> _searchIndexes = new();

    /// <summary>這一輪搜尋字在每張資料格上符合的列；列篩選與分頁數字讀同一份，不比兩次。</summary>
    private readonly Dictionary<DataGrid, HashSet<object>> _hits = new();

    /// <summary>這一輪搜尋字在指令碼上的命中；分頁數字與畫面上的高亮讀同一份。</summary>
    private MatchHighlightSet? _scriptHits;

    private readonly List<ContextMenu> _contextMenus = new();

    /// <summary>內建對照表的分頁，依需要長出來之後就留著重複使用。</summary>
    private readonly List<ReferenceTab> _referenceTabs = new();

    /// <summary>目前畫的是手上就有的一份說明（內建名稱或片段），而不是資料庫物件。</summary>
    private DocumentView? _document;

    /// <summary>目前顯示的結構；分頁按需填內容時要回頭讀它。</summary>
    private SqlObjectStructure? _structure;

    /// <summary>指令碼只組一次；複製與顯示都用同一份。</summary>
    private string? _scriptText;

    /// <summary>搜尋框裡目前生效的比對器；沒有搜尋字時 null。</summary>
    private TextMatcher? _matcher;

    /// <summary>浮動預覽貼著的編輯器；停靠在工具視窗時沒有。</summary>
    private readonly ITextView? _textView;

    /// <param name="textView">
    /// 浮在這個編輯器上時傳入：搜尋框握著鍵盤的期間，殼層照這個查詢視窗解析的按鍵要交還回來。
    /// 停靠的工具視窗傳 null，殼層本來就照它自己派送。
    /// </param>
    public SqlStructurePanel(ITextView? textView)
    {
        _textView = textView;
        VsThemeBrushes.Apply(this);
        _grids = new SqlStructureGrids(CreateGridMenu);

        _status = SqlAssistChrome.CreateStatusText(SqlAssistChrome.DefaultMetrics);
        _status.Margin = new Thickness(24, 0, 24, 6);

        var columns = _grids.Create(
            ("#", nameof(ColumnRow.Ordinal)),
            (SqlKindText.Column, nameof(ColumnRow.Name)),
            (CommonText.Type, nameof(ColumnRow.DataType)),
            new GridColumn(CommonText.Description, nameof(ColumnRow.Description), optional: true, fill: true),
            new GridColumn(PreviewText.HeaderComputed, nameof(ColumnRow.Computed), GridColumn.TextWidth, optional: true),
            new GridColumn(PreviewText.HeaderDefault, nameof(ColumnRow.Default), GridColumn.TextWidth, optional: true));

        // NULL、PK、IDENTITY 三個文字欄收成一欄膠囊，插在型別後面。
        // 它與文字欄一樣可收：一張全部可為 NULL、又沒有主索引鍵的表一個徽章都沒有。
        _grids.InsertTemplate(
            columns, 3, PreviewText.HeaderFlags, nameof(ColumnRow.Flags),
            metrics => PreviewChrome.CreateFlagsCellTemplate(nameof(ColumnRow.FlagList), metrics));

        var indexes = _grids.Create(
            (PreviewText.HeaderIndex, nameof(IndexRow.Name)),
            (CommonText.Kind, nameof(IndexRow.Kind)),
            (PreviewText.HeaderKeyColumns, nameof(IndexRow.KeyColumns)),
            new GridColumn("INCLUDE", nameof(IndexRow.IncludedColumns), optional: true),
            new GridColumn(PreviewText.HeaderFilter, nameof(IndexRow.Filter), GridColumn.TextWidth, optional: true),
            new GridColumn(PreviewText.HeaderOptions, nameof(IndexRow.Options), optional: true),
            new GridColumn(PreviewText.HeaderLocation, nameof(IndexRow.Location), optional: true));

        var foreignKeys = _grids.Create(
            (PreviewText.HeaderForeignKey, nameof(ForeignKeyRow.Name)),
            new GridColumn(PreviewText.HeaderReferences, nameof(ForeignKeyRow.Columns), fill: true),
            new GridColumn(PreviewText.HeaderActions, nameof(ForeignKeyRow.Actions), optional: true),
            new GridColumn(CommonText.Status, nameof(ForeignKeyRow.State), optional: true));

        var checks = _grids.Create(
            (SqlKindText.Constraint, nameof(CheckRow.Name)),
            new GridColumn(SqlKindText.Column, nameof(CheckRow.Column), optional: true),
            new GridColumn(CommonText.Definition, nameof(CheckRow.Definition), fill: true),
            new GridColumn(CommonText.Status, nameof(CheckRow.State), optional: true));

        var triggers = _grids.Create(
            (SqlKindText.Trigger, nameof(TriggerRow.Name)),
            new GridColumn(CommonText.Status, nameof(TriggerRow.State), optional: true));

        var parameters = _grids.Create(
            ("#", nameof(ParameterRow.Ordinal)),
            (SqlKindText.Parameter, nameof(ParameterRow.Name)),
            (CommonText.Type, nameof(ParameterRow.DataType)),
            new GridColumn(PreviewText.HeaderDirection, nameof(ParameterRow.Direction), optional: true));

        // 順序照使用者要問的次序：這張表有什麼（欄位）、它怎麼被找到（索引）、
        // 它跟誰有關（外來鍵）、什麼資料進得來（條件約束）、寫進去之後還會發生
        // 什麼（觸發程序）。參數只有模組有，與上面五個互斥。
        _gridTabs = new[]
        {
            new GridTab(
                SqlKindText.Columns,
                SqlIcon.Column,
                columns,
                requiresStructure: false,
                structure => structure.Columns.Count,
                structure => Map(structure.Columns, column => new ColumnRow(column))),
            new GridTab(
                PreviewText.TabIndexes,
                SqlIcon.Index,
                indexes,
                requiresStructure: true,
                structure => structure.Indexes.Count,
                structure => Map(structure.Indexes, index => new IndexRow(index))),
            new GridTab(
                PreviewText.TabForeignKeys,
                SqlIcon.ForeignKey,
                foreignKeys,
                requiresStructure: true,
                structure => structure.ForeignKeys.Count,
                structure => Map(structure.ForeignKeys, key => new ForeignKeyRow(key))),
            new GridTab(
                SqlKindText.Constraints,
                SqlIcon.CheckConstraint,
                checks,
                requiresStructure: true,
                structure => structure.CheckConstraints.Count,
                structure => Map(structure.CheckConstraints, check => new CheckRow(check))),
            new GridTab(
                SqlKindText.Triggers,
                SqlIcon.Trigger,
                triggers,
                requiresStructure: true,
                structure => structure.Triggers.Count,
                structure => Map(structure.Triggers, trigger => new TriggerRow(trigger))),
            new GridTab(
                SqlKindText.Parameters,
                SqlIcon.Parameter,
                parameters,
                requiresStructure: false,
                structure => structure.Parameters.Count,
                structure => Map(structure.Parameters, parameter => new ParameterRow(parameter)))
        };

        // 指令碼走共用的唯讀 SQL 檢視：著色、原文複製與命中導覽與 SQL Search／Memory 的
        // 預覽是同一份，這裡不再自己養一個 RichTextBox。
        _script = new SqlReadOnlyViewer(embedded: true) { ReportError = message => _status.Text = message };
        TrackContextMenu(_script.Menu);
        _scriptMatches = new SqlMatchNavigation(_script);
        _scriptHeader = new SqlTabHeader(PreviewText.TabScript, SqlIcon.Script);
        _scriptTab = SqlAssistChrome.CreateTab(_scriptHeader, _script);

        _tabs = new TabControl
        {
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            FontFamily = SqlAssistChrome.InterfaceFont,
            Template = SqlAssistChrome.CreateTabControlTemplate()
        }.WithTheme(TabControl.BackgroundProperty, ThemeBrush.ListBackground);

        foreach (var tab in _gridTabs)
        {
            _tabs.Items.Add(tab.Item);
        }

        _tabs.Items.Add(_scriptTab);

        // 緊接在欄位後面：看完有哪些欄位，下一個問題就是裡面都放些什麼。
        _rowSample = new SqlRowSampleView(
            _grids, SqlRowSampleHistory.Shared, action => SqlAssistPlatformGuard.Run("操作資料預覽", action))
        {
            Report = ShowStatus
        };
        _rowSample.RowsChanged += (_, grid) => OnRowsChanged(grid);
        _rowsHeader = new SqlTabHeader(RowPreviewText.Tab, SqlIcon.Preview);
        _rowsTab = SqlAssistChrome.CreateTab(_rowsHeader, _rowSample);
        _rowsTab.Visibility = Visibility.Collapsed;
        _tabs.Items.Insert(1, _rowsTab);
        _conditionTheme = new SqlScriptTheme(_rowSample.ConditionBar.ScriptHost);
        _conditionTheme.Updated += (_, _) => _rowSample.ConditionBar.RefreshColors();

        _tabs.SelectionChanged += OnTabSelectionChanged;

        _search = SqlAssistChrome.CreateTextBox(ToolMetrics);
        _search.ToolTip = PreviewText.SearchToolTip;
        AutomationProperties.SetName(_search, PreviewText.SearchName);
        _search.TextChanged += (_, _) => SqlAssistPlatformGuard.Run("輸入結構預覽搜尋", OnSearchTextChanged);

        _clearSearch = SqlAssistChrome.CreateIconButton(SqlIcon.Clear, CommonText.ClearSearch);
        _clearSearch.IsEnabled = false;
        _clearSearch.Focusable = false;
        _clearSearch.Click += (_, _) => SqlAssistPlatformGuard.Run("清除結構預覽搜尋", () => ResetSearch(keepFocus: true));

        _searchBar = SqlAssistChrome.CreateInputBar(SqlIcon.Search, _search, _clearSearch);
        _searchBar.Width = SearchWidth;

        _keyInput = (_searchBar, _search);
        foreach (var scope in new UIElement[] { _searchBar, _rowSample.ConditionBar })
        {
            scope.IsKeyboardFocusWithinChanged += (_, _) => SqlAssistPlatformGuard.Run("交接預覽輸入框的按鍵", UpdateKeyCapture);
        }

        _searchDelay = new DelayedAction(
            Dispatcher, SqlAssistChrome.Debounce.Search, "套用結構預覽搜尋", ApplySearch, DispatcherPriority.Input);

        // 導覽只屬於指令碼分頁：資料格的命中是用篩選看的，一列一列走沒有意義。
        _scriptNavigation = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        foreach (var item in _scriptMatches.ToolbarItems)
        {
            _scriptNavigation.Children.Add(item);
        }

        // 換行是一個維持著的狀態不是一次動作，所以是開關不是按鈕。
        _wrap = SqlAssistChrome.CreateIconToggle(SqlIcon.Wrap, PreviewText.WrapToggle);
        _wrap.Focusable = false;
        _wrap.Checked += (_, _) => SqlAssistPlatformGuard.Run("預覽換行", () => SetWrap(true));
        _wrap.Unchecked += (_, _) => SqlAssistPlatformGuard.Run("預覽取消換行", () => SetWrap(false));

        // 一顆複製：有選取就複製選取，沒有就是完整的 CREATE 指令碼——那是按下去的人多半要的；
        // 「整個表格」這種少用的留在右鍵選單。
        var copy = SqlAssistChrome.CreateIconButton(SqlIcon.Copy, PreviewText.CopyButton);
        copy.Focusable = false;
        copy.Click += (_, _) => SqlAssistPlatformGuard.Run("複製結構預覽", CopyCurrent);

        // 搜尋｜導覽｜換行與複製：搜尋改變「看哪些」，後面那一群改變「怎麼看、拿去哪」。
        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        tools.Children.Add(_searchBar);
        tools.Children.Add(SqlAssistChrome.CreateGroupDivider());
        tools.Children.Add(_scriptNavigation);
        tools.Children.Add(_wrap);
        tools.Children.Add(copy);
        SqlAssistChrome.SetTabStripTrailing(_tabs, tools);

        var footer = new Grid();
        footer.Children.Add(_status);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_header, 0);
        Grid.SetRow(_tabs, 1);
        Grid.SetRow(footer, 2);
        layout.Children.Add(_header);
        layout.Children.Add(_tabs);
        layout.Children.Add(footer);
        layout.WithTheme(Panel.BackgroundProperty, ThemeBrush.WindowBackground);

        // 原生圖示依實際底色轉換，避免深色與高對比主題出現不相容的光暈。
        layout.SetBinding(ImageThemingUtilities.ImageBackgroundColorProperty, new Binding(nameof(Panel.Background))
        {
            Source = layout,
            Converter = new BrushToColorConverter()
        });

        // 版面計算的模式交給排版而不是像素對齊：字距在小字級下才不會忽寬忽窄。
        TextOptions.SetTextFormattingMode(layout, TextFormattingMode.Ideal);

        // 整組字級都從設定推導，這裡沒有任何寫死的數字可以跟設定不同步。
        ApplyFontSize(SqlAssistSettingsStore.Current.PreviewFontSize);

        Content = layout;

        // 顯示時不主動搶焦點：使用者還在打字，游標必須留在編輯器裡。
        // 點進來才接受焦點，那時才需要能夠拉選文字或輸入搜尋字。
        Focusable = false;

        // 看不見時不再握著鍵盤：切到別的分頁時浮動預覽整個藏起來，搜尋框卻還記著自己在交還按鍵。
        IsVisibleChanged += (_, _) => SqlAssistPlatformGuard.Run("放開結構預覽搜尋的按鍵", () =>
        {
            if (!IsVisible)
            {
                ShellKeyCapture.End(this);
            }
        });
    }

    /// <summary>右鍵選單是另一個 Popup，Agent 要把它一起算進聚合焦點。</summary>
    public event EventHandler? InteractionFocusGained;

    public event EventHandler? InteractionFocusLost;

    /// <summary>使用者在內容裡按下 Esc（搜尋框沒有字時）；收不收由宿主決定。</summary>
    public event EventHandler? CloseRequested;

    /// <summary>抬頭那一列；浮動預覽在這裡接「拖抬頭搬動」。</summary>
    public FrameworkElement Header => _header;

    /// <summary>抬頭右上角的宿主工具（圖釘、移到工具視窗、關閉）；null 是不放。</summary>
    public UIElement? HeaderTools
    {
        get => _header.Tools;
        set => _header.Tools = value;
    }

    /// <summary>
    /// 頁尾狀態列的左右內距；浮動預覽讓開角落握把，停靠時不必。
    /// </summary>
    public double StatusInset
    {
        set => _status.Margin = new Thickness(value, 0, value, 6);
    }

    public bool HasOpenContextMenu => _openContextMenuCount > 0;

    // 只有浮動預覽會登記到 ShellKeyCapture，而它一定有編輯器；停靠的那一份殼層照工具視窗派送按鍵。
    ITextView IShellKeyTarget.View => _textView ?? throw new InvalidOperationException();

    UIElement IShellKeyTarget.Scope => _keyInput.Scope;

    IInputElement IShellKeyTarget.FocusTarget => _keyInput.Input;

    bool IShellKeyTarget.OwnsExecute => ReferenceEquals(_keyInput.Input, _rowSample.ConditionBar.Input);

    void IShellKeyTarget.Cancel() => HandleEscape();

    public void CloseTransientPopups()
    {
        foreach (var menu in _contextMenus)
        {
            menu.IsOpen = false;
        }

        _openContextMenuCount = 0;
    }

    /// <summary>
    /// 收起來就是這一次看完了：清掉搜尋字。
    /// </summary>
    /// <remarks>
    /// 下一次打開是另一件事，留著上一次的搜尋字只會讓使用者以為那張表少了幾欄。由宿主在
    /// 真的收起時呼叫，不掛在「看不見」上：切到別的分頁再回來、停靠的工具視窗換到後面，
    /// 都還是同一次在看。
    /// </remarks>
    public void ClearSearch() => ResetSearch(keepFocus: false);

    /// <summary>搜尋框；Ctrl+F 與打開工具視窗時焦點落在這裡。</summary>
    public UIElement SearchInput => _search;

    /// <summary>「資料」分頁的連線與開窗；由握有中繼資料服務的那一層接上。</summary>
    public ISqlRowSampleHost? RowSampleHost
    {
        set => _rowSample.Host = value;
    }

    /// <summary>換主體或收起時，不再等還沒回來的資料列。</summary>
    public void StopLoadingRows() => _rowSample.Stop();

    /// <summary>頁尾那一句；宿主的操作結果（例如重設尺寸）也寫在這裡，不另開一條訊息。</summary>
    public void ShowStatus(string text) => _status.Text = text;

    /// <summary>換一個物件：標題先出來，內容等資料到齊。</summary>
    public void SetTarget(SqlObjectInfo objectInfo)
    {
        _structure = null;
        _scriptText = null;
        ResetContent();
        LeaveDocument();
        _header.ShowObject(objectInfo);
        _header.ShowPills(pending: CommonText.Loading);
        _header.SetLead(string.Empty, null);
        _status.Text = string.Empty;
        ClearTabs();
    }

    /// <summary>
    /// 顯示一個內建名稱的完整說明：簽章、用途、範例，以及各引數的對照表。
    /// </summary>
    /// <remarks>
    /// 與物件結構共用同一個視窗殼層、同一套擺放、縮放與複製。內容則完全不同：
    /// 沒有查詢也沒有分層載入，資料是隨組件發布的一份，因此直接填完。範例沿用指令碼分頁：
    /// 那是同一個唯讀的著色檢視，換一個標題就是了。
    /// </remarks>
    public void ShowBuiltIn(SqlBuiltInDoc doc) => ShowDocument(new DocumentView(
        doc.Name,
        doc.Kind.ToSuggestionKind(),
        doc.Kind.GetDisplayName(),
        doc.Signature,
        doc.Summary,
        // 多段範例接成一份的組法只看資料就決定得了，放在 Core（SqlBuiltInExampleText）。
        SqlBuiltInExampleText.Combine(doc.Examples),
        CommonText.Example,
        doc.References,
        PreviewText.CopiedExample));

    /// <summary>顯示一個片段選下去之後實際插入的文字；片段的程式碼只畫在這裡。</summary>
    public void ShowSnippet(SqlSnippet snippet) => ShowDocument(new DocumentView(
        snippet.Title,
        SuggestionKind.Snippet,
        SqlKindText.Snippet,
        string.Empty,
        snippet.Description,
        SqlSnippetPreview.Text(snippet),
        PreviewText.TabScript,
        Array.Empty<SqlBuiltInReference>(),
        PreviewText.CopiedFullScript));

    /// <summary>
    /// 畫一份手上就有的說明。
    /// </summary>
    /// <remarks>
    /// 不走「只填看得見的分頁」那條路：那條路省的是查詢與版面計算，而這裡兩者都沒有。
    /// </remarks>
    private void ShowDocument(DocumentView document)
    {
        _structure = null;
        _document = document;
        ResetContent();
        ClearTabs();

        _header.ShowDocument(document.Title, document.Kind, document.KindName);
        _header.SetLead(document.Signature, document.Summary);
        _status.Text = string.Empty;

        foreach (var tab in _gridTabs)
        {
            tab.Item.Visibility = Visibility.Collapsed;
        }

        _scriptText = document.Sql;
        _scriptHeader.Label = document.SqlLabel;
        _scriptTab.Visibility = SqlAssistChrome.VisibleWhen(document.Sql.Length > 0);
        _rowsTab.Visibility = Visibility.Collapsed;

        for (var index = 0; index < _referenceTabs.Count || index < document.References.Count; index++)
        {
            var tab = EnsureReferenceTab(index);

            if (index >= document.References.Count)
            {
                tab.Item.Visibility = Visibility.Collapsed;
                tab.Grid.ItemsSource = null;
                continue;
            }

            FillReference(tab, document.References[index]);
        }

        // 落在對照表而不是範例：使用者是從提示點進來的，那段範例他剛剛才看過，
        // 而他要的是「style 到底有哪些」。沒有對照表時才退回範例。
        _tabs.SelectedItem = document.References.Count > 0
            ? _referenceTabs[0].Item
            : FirstVisibleTab();

        PopulateSelectedTab();
        UpdateSearchResults();
    }

    private void FillReference(ReferenceTab tab, SqlBuiltInReference reference)
    {
        tab.Header.Label = reference.Title;
        tab.Item.Visibility = Visibility.Visible;

        for (var column = 0; column < tab.Grid.Columns.Count; column++)
        {
            var used = column < reference.Columns.Count;
            tab.Grid.Columns[column].Header = used ? reference.Columns[column] : string.Empty;
            tab.Grid.Columns[column].Visibility = SqlAssistChrome.VisibleWhen(used);
        }

        var rows = new List<ReferenceRow>(reference.Rows.Count);

        foreach (var row in reference.Rows)
        {
            rows.Add(new ReferenceRow(row));
        }

        tab.Grid.ItemsSource = rows;
        tab.Header.ShowTotal(rows.Count);
        ApplyFilter(tab.Grid);
    }

    private ReferenceTab EnsureReferenceTab(int index)
    {
        if (index < _referenceTabs.Count)
        {
            return _referenceTabs[index];
        }

        var grid = _grids.Create(
            (string.Empty, nameof(ReferenceRow.Cell1)),
            new GridColumn(string.Empty, nameof(ReferenceRow.Cell2), GridColumn.TextWidth),
            new GridColumn(string.Empty, nameof(ReferenceRow.Cell3), GridColumn.TextWidth),
            new GridColumn(string.Empty, nameof(ReferenceRow.Cell4), GridColumn.TextWidth));

        var header = new SqlTabHeader(string.Empty, SqlIcon.Reference);
        var item = SqlAssistChrome.CreateTab(header, grid);
        item.Visibility = Visibility.Collapsed;

        _tabs.Items.Add(item);
        var tab = new ReferenceTab(item, header, grid);
        _referenceTabs.Add(tab);
        return tab;
    }

    /// <summary>顯示一段訊息取代內容，例如沒有連線或這一項沒有結構。</summary>
    public void ShowMessage(string title, string message)
    {
        _structure = null;
        _scriptText = null;
        ResetContent();
        LeaveDocument();

        _header.ShowMessage(title);
        _header.SetLead(string.Empty, message);
        _status.Text = string.Empty;
        ClearTabs();
    }

    /// <summary>
    /// 先用第二層的欄位把畫面填起來。
    /// </summary>
    /// <remarks>
    /// 建議清單走過的物件，欄位早就在快取裡了。索引與外來鍵還要一次查詢，
    /// 但沒有理由讓已經拿得到的欄位陪著等——先畫欄位，其餘到齊再補。
    /// </remarks>
    public void PopulatePartial(SqlObjectDetail detail)
    {
        Populate(new SqlObjectStructure(detail, structurePending: true));
    }

    public void Populate(SqlObjectStructure structure)
    {
        _structure = structure;
        _scriptText = null;
        ResetContent();
        LeaveDocument();
        _header.ShowObject(structure.Object);
        // 切頁可能同步回報顯示失敗，不能在填入之後再把那句訊息清掉。
        _status.Text = string.Empty;

        // 空的分頁留在畫面上只會讓人多點一次才知道沒東西。第四層還沒到齊時，
        // 靠它的那幾頁一律不顯示——空清單在那個時候不是答案。
        foreach (var tab in _gridTabs)
        {
            var count = tab.Count(structure);
            tab.Item.Visibility = SqlAssistChrome.VisibleWhen((!structure.IsStructurePending || !tab.RequiresStructure) && count > 0);
            tab.Header.ShowTotal(count);
        }

        _scriptTab.Visibility = SqlAssistChrome.VisibleWhen(!structure.IsStructurePending);
        _rowsTab.Visibility = SqlAssistChrome.VisibleWhen(
            structure.Columns.Count > 0 && SqlRowSampleSource.Supports(structure.Object));
        _rowSample.SetStructure(_rowsTab.Visibility == Visibility.Visible ? structure : null);

        if (_tabs.SelectedItem is not TabItem selected || selected.Visibility != Visibility.Visible)
        {
            _tabs.SelectedItem = FirstVisibleTab();
        }

        PopulateSelectedTab();
        UpdateSearchResults();
        ShowStructurePills(structure);
        _header.SetLead(string.Empty, structure.Description);
    }

    private void ShowStructurePills(SqlObjectStructure structure)
    {
        if (structure.IsStructurePending)
        {
            _header.ShowPills(pending: PreviewText.IndexesLoading);
        }
        else if (structure.IsStructureUnavailable)
        {
            _header.ShowPills(failed: true);
        }
        else if (structure.PrimaryKey is { } primaryKey)
        {
            _header.ShowPills(primaryKey: primaryKey.DescribeKeyColumnNames());
        }
        else
        {
            _header.ShowPills(noPrimaryKey: structure.Object.Kind == SqlObjectKind.Table);
        }
    }

    private TabItem? FirstVisibleTab()
    {
        foreach (TabItem tab in _tabs.Items)
        {
            if (tab.Visibility == Visibility.Visible)
            {
                return tab;
            }
        }

        return null;
    }

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs eventArgs)
    {
        // 分頁裡的 DataGrid 換選取列時也會冒泡到這裡，那不是換分頁。
        if (!ReferenceEquals(eventArgs.OriginalSource, _tabs))
        {
            return;
        }

        PopulateSelectedTab();

        // 換物件也會填這一頁，那時不查；只有真的切過來才算使用者要看。
        if (ReferenceEquals(_tabs.SelectedItem, _rowsTab))
        {
            _rowSample.Open();
        }
    }

    /// <summary>
    /// 只填目前看得見的分頁。
    /// </summary>
    /// <remarks>
    /// 五個分頁一起填，等於每換一個物件就建立五份資料列與五次版面計算，
    /// 而使用者一次只看得到一個。切過去時再填，成本就落在他真的要看的那一次。
    /// </remarks>
    private void PopulateSelectedTab()
    {
        if (_tabs.SelectedItem is not TabItem tab)
        {
            return;
        }

        _scriptNavigation.Visibility = SqlAssistChrome.VisibleWhen(ReferenceEquals(tab, _scriptTab));

        if (_structure is null && _document is null)
        {
            return;
        }

        if (!_populated.Add(tab))
        {
            return;
        }

        try
        {
            if (ReferenceEquals(tab, _scriptTab))
            {
                ShowScript();
            }
            else if (ReferenceEquals(tab, _rowsTab))
            {
                _rowSample.Present();
            }
            else if (FindGridTab(tab) is { } grid && _structure is { } structure)
            {
                grid.Grid.ItemsSource = GetRows(grid, structure);
                ApplyFilter(grid.Grid);
            }
        }
        catch (Exception exception)
        {
            // 不走 SqlAssistPlatformGuard：使用者是自己切到這個分頁的，
            // 一片空白而沒有任何說明會被當成資料真的是空的。
            _populated.Remove(tab);
            SqlAssistDiagnostics.WriteAlways($"填入預覽分頁失敗：{exception}");
            _status.Text = PreviewText.DisplayFailed(exception.Message);
        }
    }

    /// <summary>指令碼連同命中一起換上；有命中就停在第一處。</summary>
    private void ShowScript()
    {
        var highlights = ScriptHits();
        _scriptMatches.Show(GetScript(), highlights);

        // 少標了一定要說，否則使用者按到最後一處就以為看完了。
        if (highlights.IsTruncated)
        {
            _status.Text = MatchHighlights.TruncatedNotice;
        }
    }

    /// <summary>
    /// 這一頁的資料列；第一次建出來時順便照這份資料收好空欄。
    /// </summary>
    /// <remarks>
    /// 收欄跟著資料列只做一次：填入與搜尋數命中都從這裡拿列，而還沒切過去的分頁，欄的收合
    /// 還停在上一個物件——上一張表沒有說明、這一張有的話，說明裡的命中就數不到。
    /// </remarks>
    private System.Collections.IEnumerable GetRows(GridTab tab, SqlObjectStructure structure)
    {
        if (!_rows.TryGetValue(tab, out var rows))
        {
            rows = tab.Rows(structure);
            _rows.Add(tab, rows);
            _grids.CollapseEmptyColumns(tab.Grid, rows);
        }

        return rows;
    }

    private GridTab? FindGridTab(TabItem item)
    {
        foreach (var tab in _gridTabs)
        {
            if (ReferenceEquals(tab.Item, item))
            {
                return tab;
            }
        }

        return null;
    }

    /// <summary>換一份內容之前丟掉上一份留下的東西：填過的分頁與建好的資料列。</summary>
    private void ResetContent()
    {
        _populated.Clear();
        _rows.Clear();
        _searchIndexes.Clear();
        _hits.Clear();
        _scriptHits = null;
    }

    private void ClearTabs()
    {
        foreach (var tab in _gridTabs)
        {
            tab.Grid.ItemsSource = null;
            tab.Header.ShowTotal(null);
        }

        _rowSample.SetStructure(null);
        _rowsHeader.ShowTotal(null);
        _scriptHeader.ShowTotal(null);
        _scriptMatches.Clear();
    }

    /// <summary>「資料」分頁換了一批列或換了看得見的欄：上一批的索引與命中不能再用。</summary>
    private void OnRowsChanged(DataGrid grid)
    {
        _searchIndexes.Remove(grid);
        _hits.Remove(grid);
        ApplyFilter(grid);
        ShowRowHits();
    }

    /// <summary>「資料」分頁的數字只有命中數：總數是取樣上限，寫在分頁上會被當成資料表的列數。</summary>
    private void ShowRowHits()
    {
        var grid = _rowSample.VisibleGrid;

        if (_rowSample.HasRows && grid.ItemsSource is { } rows && FindHits(grid, rows) is { } hits)
        {
            _rowsHeader.ShowHits(hits.Count);
        }
        else
        {
            _rowsHeader.ShowTotal(null);
        }
    }

    /// <summary>
    /// 換回資料庫物件那一組內容。
    /// </summary>
    /// <remarks>
    /// 對照表分頁收掉、指令碼分頁的標題換回來。少了這一步的症狀是看過一次
    /// <c>CONVERT</c> 之後，接下來每一個資料表都帶著一個「style（日期時間）」分頁。
    /// </remarks>
    private void LeaveDocument()
    {
        if (_document is null)
        {
            return;
        }

        _document = null;
        _scriptHeader.Label = PreviewText.TabScript;

        foreach (var tab in _referenceTabs)
        {
            tab.Item.Visibility = Visibility.Collapsed;
            tab.Grid.ItemsSource = null;
        }
    }

    private string GetScript()
    {
        if (_scriptText is not null || _structure is null)
        {
            return _scriptText ?? string.Empty;
        }

        // 使用者切到指令碼分頁、按下複製或搜尋才會走到這裡，因此是 User。裡面還有一則
        // 「執行結構健檢」——那一段才是真正花時間的部分。
        using var notification = NotificationCenter.Default.Begin(NotificationCatalog.GeneratingObjectScript,
            NotificationKind.Preview, NotificationOrigin.User, NotificationLevel.Info,
            _structure.Object.QualifiedName);
        return _scriptText = _structure.BuildScript(
            SqlScriptPreferences.Create(Environment.NewLine, _structure.Object));
    }

    private void OnSearchTextChanged()
    {
        _clearSearch.IsEnabled = _search.Text.Length > 0;
        _searchDelay.Restart();
    }

    /// <summary>
    /// 輸入框握著鍵盤的期間，殼層解析成編輯器命令的按鍵交還給它。
    /// </summary>
    /// <remarks>
    /// Backspace、Delete、方向鍵與 Enter 在「文字編輯器」範圍都有繫結，殼層照作用中的
    /// 查詢視窗把它們送進命令鏈；不接回來的話，在搜尋框裡按 Backspace 刪的是後面那份 SQL。
    ///
    /// 每次都照現在的焦點重算，不看是哪一個輸入框通知的：焦點從一個輸入框換到另一個時會各通知
    /// 一次，照通知的那一個決定，先拿到的可能被後放開的清掉。
    /// </remarks>
    private void UpdateKeyCapture()
    {
        if (_searchBar.IsKeyboardFocusWithin)
        {
            _keyInput = (_searchBar, _search);
        }
        else if (_rowSample.ConditionBar.IsKeyboardFocusWithin)
        {
            _keyInput = (_rowSample.ConditionBar, _rowSample.ConditionBar.Input);
        }
        else
        {
            ShellKeyCapture.End(this);
            return;
        }

        if (_textView is not null)
        {
            ShellKeyCapture.Begin(this);
        }
    }

    /// <summary>清掉搜尋字，立刻還原所有分頁；不等去彈跳。</summary>
    private void ResetSearch(bool keepFocus)
    {
        _searchDelay.Cancel();

        if (_search.Text.Length > 0)
        {
            _search.Clear();
            _searchDelay.Cancel();
        }

        if (_matcher is not null)
        {
            ApplySearch();
        }

        if (keepFocus)
        {
            _search.Focus();
        }
    }

    /// <summary>
    /// 套用搜尋字：資料格只留符合的列並標出命中，指令碼標出每一處，分頁換成命中數。
    /// </summary>
    /// <remarks>
    /// 資料格用篩選不用導覽：一百多欄的表只標出命中而不篩，使用者照樣要一路捲下去找。
    /// 指令碼反過來，篩掉幾行就讀不懂了，所以是高亮加上一處一處走。
    /// 比對走 <see cref="TextMatcher"/> 的字面比對、不分大小寫，與 SQL Search 的本文同一套。
    /// </remarks>
    private void ApplySearch()
    {
        var pattern = _search.Text.Trim();

        // 只差在頭尾空白的那一次不重做：篩選、數字與高亮都會是同一份結果。
        if (pattern == (_matcher?.Pattern ?? string.Empty))
        {
            return;
        }

        _matcher = pattern.Length == 0 ? null : new TextMatcher(pattern, TextMatchOptions.None);
        _hits.Clear();
        _scriptHits = null;

        foreach (var grid in _grids.All)
        {
            if (grid.ItemsSource is not null)
            {
                ApplyFilter(grid);
            }
        }

        // 儲存格裡的高亮讀的是繼承下去的比對器，換一個值看得見的格子一起重畫。放在篩選之後：
        // 篩選已經把舊的列收掉，先換比對器的話那些馬上要丟掉的格子會白白重畫一次。
        SqlHighlightText.SetMatcher(_tabs, _matcher);

        // 指令碼只在眼前時重排：整份重新著色是這條路上最貴的一步，看不到的那一份等切過去再排。
        if (ReferenceEquals(_tabs.SelectedItem, _scriptTab) && _populated.Contains(_scriptTab))
        {
            _status.Text = string.Empty;
            ShowScript();
        }
        else
        {
            _populated.Remove(_scriptTab);
        }

        UpdateSearchResults();
    }

    private void ApplyFilter(DataGrid grid)
    {
        grid.Items.Filter = grid.ItemsSource is { } rows && FindHits(grid, rows) is { } hits
            ? new Predicate<object>(hits.Contains)
            : null;
    }

    /// <summary>
    /// 這一輪搜尋字在一張資料格上符合的列；沒有搜尋字時 null。
    /// </summary>
    /// <remarks>
    /// 索引跟著資料列與欄的收合走，一個物件建一次；比對結果跟著搜尋字走，一個字比一次，
    /// 列篩選與分頁上的數字都從這裡拿。還沒切過去的分頁沒有綁上資料列，由呼叫端交進來。
    /// </remarks>
    private HashSet<object>? FindHits(DataGrid grid, System.Collections.IEnumerable rows)
    {
        if (_matcher is not { } matcher)
        {
            return null;
        }

        if (!_hits.TryGetValue(grid, out var hits))
        {
            if (!_searchIndexes.TryGetValue(grid, out var index))
            {
                index = SqlDataGridText.CreateSearchIndex(grid, rows);
                _searchIndexes.Add(grid, index);
            }

            hits = index.Match(matcher);
            _hits.Add(grid, hits);
        }

        return hits;
    }

    private MatchHighlightSet ScriptHits() => _scriptHits ??= MatchHighlights.Locate(_matcher, GetScript());

    /// <summary>
    /// 分頁上的數字：沒有搜尋時是總數，有搜尋時是命中數。
    /// </summary>
    /// <remarks>
    /// 還沒切過去的分頁也要數：命中落在哪一頁正是使用者要從分頁上讀到的事。資料列建一次
    /// 就留著給填入用；指令碼只在搜尋時才組，那時使用者本來就在找東西。
    /// </remarks>
    private void UpdateSearchResults()
    {
        if (_matcher is null)
        {
            RestoreTotals();
            return;
        }

        foreach (var tab in _gridTabs)
        {
            if (tab.Item.Visibility == Visibility.Visible && _structure is { } structure)
            {
                tab.Header.ShowHits(FindHits(tab.Grid, GetRows(tab, structure))?.Count ?? 0);
            }
        }

        foreach (var tab in _referenceTabs)
        {
            if (tab.Item.Visibility == Visibility.Visible && tab.Grid.ItemsSource is { } rows)
            {
                tab.Header.ShowHits(FindHits(tab.Grid, rows)?.Count ?? 0);
            }
        }

        ShowRowHits();

        if (_scriptTab.Visibility == Visibility.Visible)
        {
            _scriptHeader.ShowHits(ScriptHits().Count);
        }
    }

    private void RestoreTotals()
    {
        if (_structure is { } structure)
        {
            foreach (var tab in _gridTabs)
            {
                tab.Header.ShowTotal(tab.Count(structure));
            }
        }

        foreach (var tab in _referenceTabs)
        {
            tab.Header.ShowTotal(tab.Grid.ItemsSource is ICollection<ReferenceRow> rows ? rows.Count : null);
        }

        _rowsHeader.ShowTotal(null);
        _scriptHeader.ShowTotal(null);
    }

    private void SetWrap(bool wrap)
    {
        _grids.SetWrap(wrap);
        _script.SetWrap(wrap);
    }

    /// <summary>Esc 一次收一層：搜尋字、資料分頁裡開著的建議或單筆，都沒有了才關視窗。</summary>
    private void HandleEscape()
    {
        if (_search.IsKeyboardFocusWithin && _search.Text.Length > 0)
        {
            ResetSearch(keepFocus: true);
            return;
        }

        if (ReferenceEquals(_tabs.SelectedItem, _rowsTab) && _rowSample.HandleEscape())
        {
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>目前分頁上的那一張資料格；指令碼分頁沒有。</summary>
    private DataGrid? SelectedGrid =>
        ReferenceEquals(_tabs.SelectedItem, _rowsTab)
            ? _rowSample.VisibleGrid
            : (_tabs.SelectedItem as TabItem)?.Content as DataGrid;

    /// <summary>
    /// 複製目前分頁的選取內容。
    /// </summary>
    /// <remarks>
    /// 指令碼分頁沒有選取時複製整份，資料格沒有選取時什麼都不做——
    /// 資料格的「全部」是表格，使用者要的多半是指令碼，不該偷偷換一份東西給他。
    /// </remarks>
    public void CopySelection()
    {
        if (ReferenceEquals(_tabs.SelectedItem, _scriptTab))
        {
            var selected = _script.SelectedSql;
            Copy(
                selected.Length == 0 ? GetScript() : selected,
                selected.Length == 0 ? PreviewText.CopiedFullScriptNoSelection : PreviewText.CopiedSelectedScript);
            return;
        }

        if (SelectedGrid is { } grid)
        {
            var text = SqlDataGridText.Build(grid, selectedOnly: true);

            if (string.IsNullOrEmpty(text))
            {
                _status.Text = PreviewText.SelectCellsFirst;
                return;
            }

            Copy(text, PreviewText.CopiedSelectedCells);
        }
    }

    /// <summary>分頁列上那一顆複製：有選取複製選取，沒有就是完整指令碼。</summary>
    private void CopyCurrent()
    {
        if (HasSelection())
        {
            CopySelection();
        }
        else
        {
            CopyAll();
        }
    }

    /// <summary>複製整份指令碼，與目前在哪個分頁無關。</summary>
    /// <remarks>
    /// 內建說明停在對照表上時，「全部」指的是目前這張表——十六列 style
    /// 正是使用者會想貼到別處留著的東西。
    /// </remarks>
    public void CopyAll()
    {
        if (_document is { } document)
        {
            if (SelectedGrid is not null)
            {
                CopyGridAll();
                return;
            }

            Copy(GetScript(), document.CopiedMessage);
            return;
        }

        Copy(GetScript(), _structure is { CanBuildExecutableScript: true }
            ? PreviewText.CopiedFullScript
            : PreviewText.CopiedStructureSummary);
    }

    private void CopyGridAll()
    {
        if (SelectedGrid is { } grid)
        {
            Copy(SqlDataGridText.Build(grid, selectedOnly: false), PreviewText.CopiedWholeGrid);
        }
    }

    private void Copy(string text, string successMessage)
    {
        if (!string.IsNullOrEmpty(text))
        {
            SqlStatusCopy.Text(() => text, successMessage, message => _status.Text = message);
        }
    }

    private ContextMenu CreateGridMenu()
    {
        var menu = SqlAssistChrome.CreateMenu(
            SqlAssistChrome.CreateMenuItem(PreviewText.MenuCopySelectedCells, () => SqlAssistPlatformGuard.Run("複製預覽選取的儲存格", CopySelection)),
            SqlAssistChrome.CreateMenuItem(PreviewText.MenuCopyWholeGrid, () => SqlAssistPlatformGuard.Run("複製預覽整張表", CopyGridAll)),
            SqlAssistChrome.CreateMenuItem(PreviewText.MenuCopyFullScript, () => SqlAssistPlatformGuard.Run("複製預覽指令碼", CopyAll)));
        TrackContextMenu(menu);
        return menu;
    }

    private void TrackContextMenu(ContextMenu menu)
    {
        _contextMenus.Add(menu);
        menu.Opened += (_, _) => SqlAssistPlatformGuard.Run("打開結構預覽的右鍵選單", () =>
        {
            _openContextMenuCount++;
            InteractionFocusGained?.Invoke(this, EventArgs.Empty);
        });
        menu.Closed += (_, _) => SqlAssistPlatformGuard.Run("收起結構預覽的右鍵選單", () =>
        {
            _openContextMenuCount = Math.Max(0, _openContextMenuCount - 1);
            InteractionFocusLost?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>目前分頁有沒有選取的內容；決定 Ctrl+C 該不該由預覽接手。</summary>
    public bool HasSelection()
    {
        return ReferenceEquals(_tabs.SelectedItem, _scriptTab)
            ? _script.HasSelection
            : SelectedGrid is { SelectedCells.Count: > 0 };
    }

    protected override void OnPreviewKeyDown(KeyEventArgs eventArgs)
    {
        // 焦點在預覽裡時，編輯器的命令處理常式收不到按鍵，這幾個得由這裡處理。
        if (eventArgs.Key == Key.Escape)
        {
            eventArgs.Handled = true;
            HandleEscape();
            return;
        }

        var modifiers = eventArgs.KeyboardDevice.Modifiers;

        if (_search.IsKeyboardFocusWithin)
        {
            // Enter 在指令碼裡一處一處走；資料格的命中已經篩在眼前，沒有「下一處」可走。
            if (eventArgs.Key == Key.Enter && ReferenceEquals(_tabs.SelectedItem, _scriptTab))
            {
                eventArgs.Handled = true;
                _scriptMatches.Move(forward: (modifiers & ModifierKeys.Shift) == 0);
            }

            // 其餘按鍵（包括 Ctrl+C）屬於文字方塊自己。
            base.OnPreviewKeyDown(eventArgs);
            return;
        }

        if (!_rowSample.ConditionBar.IsKeyboardFocusWithin &&
            eventArgs.Key == Key.C && (modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            eventArgs.Handled = true;
            CopySelection();
            return;
        }

        base.OnPreviewKeyDown(eventArgs);
    }

    /// <summary>
    /// 套用基準字級。
    /// </summary>
    /// <remarks>
    /// 每次顯示都呼叫一次，設定改完不必重開查詢視窗就會生效。相同的值直接返回，
    /// 因為重建樣式會讓資料格重新量一次所有欄寬——那是換選取時最不該付的成本。
    ///
    /// 指令碼分頁不動，它跟的是編輯器的字型與字級；分頁列右側的工具也不動，理由見
    /// <see cref="ToolMetrics"/>。
    /// </remarks>
    public void ApplyFontSize(double baseSize)
    {
        if (Math.Abs(_fontSize - baseSize) < 0.01)
        {
            return;
        }

        _fontSize = baseSize;
        var metrics = new SqlAssistChrome.Metrics(baseSize);
        _status.FontSize = metrics.Caption;
        _tabs.FontSize = metrics.Body;
        _header.ApplyMetrics(metrics);
        _grids.SetMetrics(metrics);
    }

    public void Dispose()
    {
        _searchDelay.Cancel();
        ShellKeyCapture.End(this);
        _rowSample.Dispose();
        _conditionTheme.Dispose();
        _script.Dispose();
    }
}
