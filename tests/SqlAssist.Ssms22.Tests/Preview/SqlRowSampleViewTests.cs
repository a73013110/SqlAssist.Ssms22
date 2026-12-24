using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using SqlAssist.Core.Localization;
using SqlAssist.Core.Matching;
using SqlAssist.Core.Sampling;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Sampling;
using SqlAssist.Ssms22.Preview;
using SqlAssist.Ssms22.Tests.UI;
using SqlAssist.Ssms22.UI;
using Xunit;

namespace SqlAssist.Ssms22.Tests.Preview;

/// <summary>「資料」分頁：什麼時候才查、要回來怎麼看、條件怎麼長出來。</summary>
public sealed class SqlRowSampleViewTests
{
    /// <summary>預覽會一直換物件；停在這一頁也不能每換一個就查一次。</summary>
    [Fact]
    public void 使用者切過來才查_換了物件只等他按()
    {
        Run(view =>
        {
            view.View.SetStructure(Loan());
            view.View.Present();
            Assert.Empty(view.Host.Requests);
            Assert.Equal(RowPreviewText.NotLoaded, view.Surface.State.Title);

            view.View.Open();
            Assert.Single(view.Host.Requests);
            Assert.Equal(3, view.Grid.Items.Count);

            view.View.SetStructure(Loan(objectId: 2, name: "Copy"));
            view.View.Present();
            Assert.Single(view.Host.Requests);
            Assert.Empty(view.Grid.Items);
            Assert.Equal(RowPreviewText.Load, view.Surface.State.ActionLabel);
        });
    }

    /// <summary>先到的結構只有欄位；使用者在索引到齊之前就點過來，到齊後要自己接著讀。</summary>
    [Fact]
    public void 結構還沒到齊就點過來_到齊後自動讀取()
    {
        Run(view =>
        {
            view.View.SetStructure(Loan(isPending: true));
            view.View.Open();
            Assert.Empty(view.Host.Requests);
            Assert.Equal(SqlSurfaceKind.Loading, view.Surface.State.Kind);

            view.View.SetStructure(Loan());
            view.View.Present();
            Assert.Single(view.Host.Requests);
            Assert.Equal(3, view.Grid.Items.Count);
        });
    }

    [Fact]
    public void 回到看過的物件不必再查_條件也還在()
    {
        Run(view =>
        {
            var loan = Loan();
            view.Show(loan);
            view.Type("Status = 'A'");
            view.Press(Key.Enter);
            Assert.Equal(2, view.Host.Requests.Count);

            view.View.SetStructure(Loan(objectId: 2, name: "Copy"));
            view.View.Present();
            Assert.Equal("", view.Input.Text);

            view.View.SetStructure(loan);
            view.View.Open();
            Assert.Equal("Status = 'A'", view.Input.Text);
            Assert.Equal(2, view.Host.Requests.Count);
            Assert.Equal(3, view.Grid.Items.Count);
        });
    }

    [Fact]
    public void 換了物件之後_上一個物件的結果不得蓋上來()
    {
        Run(view =>
        {
            view.Host.Pending = new TaskCompletionSource<SqlRowSampleResult?>();
            view.View.SetStructure(Loan());
            view.View.Open();
            var late = view.Host.Pending;
            var token = view.Host.Tokens[0];

            view.View.SetStructure(Loan(objectId: 2, name: "Copy"));
            view.View.Present();
            Assert.True(token.IsCancellationRequested);

            late.SetResult(view.Host.Load(view.Host.Requests[0]));
            WpfTest.Pump(20);
            Assert.Empty(view.Grid.Items);
            Assert.Equal(RowPreviewText.NotLoaded, view.Surface.State.Title);
        });
    }

    [Fact]
    public void 停止之後留著上一批資料()
    {
        Run(view =>
        {
            view.Show(Loan());
            view.Host.Pending = new TaskCompletionSource<SqlRowSampleResult?>();
            view.Press(Key.Enter);
            Assert.Equal(SqlSurfaceKind.Loading, view.Surface.State.Kind);

            view.Click(RowPreviewText.Stop);
            Assert.True(view.Host.Tokens.Last().IsCancellationRequested);
            Assert.Equal(SqlSurfaceKind.None, view.Surface.State.Kind);
            Assert.Equal(3, view.Grid.Items.Count);
        });
    }

    /// <summary>預覽收起時不再等結果；同一個物件再打開，畫面不能停在讀取中。</summary>
    [Fact]
    public void 第一次讀取就停止_回到可以讀取的樣子()
    {
        Run(view =>
        {
            view.Host.Pending = new TaskCompletionSource<SqlRowSampleResult?>();
            view.Show(Loan());
            view.View.Stop();
            Assert.Equal(RowPreviewText.NotLoaded, view.Surface.State.Title);

            view.Host.Pending = null;
            view.View.Open();
            Assert.Equal(3, view.Grid.Items.Count);
        });
    }

    /// <summary>寫錯的條件不送出，也不把眼前的資料清掉。</summary>
    [Fact]
    public void 條件寫錯時不查詢_說明寫在條件下面()
    {
        Run(view =>
        {
            view.Show(Loan());
            view.Type("Status = 'A'; DELETE dbo.Loan");
            view.Press(Key.Enter);

            Assert.Single(view.Host.Requests);
            Assert.Equal(3, view.Grid.Items.Count);
            Assert.Contains(view.Texts(), text => text.StartsWith(ConditionPrefix, StringComparison.Ordinal));

            view.Type("Status = 'A'");
            Assert.DoesNotContain(view.Texts(), text => text.StartsWith(ConditionPrefix, StringComparison.Ordinal));
        });
    }

    [Fact]
    public void 伺服器說條件不對時_留著原本的資料()
    {
        Run(view =>
        {
            view.Show(Loan());
            view.Host.Answer = _ => SqlRowSampleResult.Failed(SqlRowSampleFailureKind.Server, "Invalid column name 'Statuss'.");
            view.Type("Statuss = 'A'");
            view.Press(Key.Enter);

            Assert.Equal(3, view.Grid.Items.Count);
            Assert.Equal(SqlSurfaceKind.None, view.Surface.State.Kind);
            Assert.Contains("Invalid column name 'Statuss'.", view.Texts());
        });
    }

    /// <summary>
    /// 暫存資料表的欄位讀的時候才知道；畫面跟著換成實際的那一份。
    /// </summary>
    /// <remarks>新開的查詢視窗看不到它，所以沒有那顆按鈕；資料也不留著，下一次執行可能就換掉了。</remarks>
    [Fact]
    public void 暫存資料表照讀回來的欄位顯示()
    {
        Run(view =>
        {
            var target = new SqlObjectInfo(0, "", "#Loan", SqlObjectKind.TemporaryTable);
            var declared = new SqlObjectStructure(new SqlObjectDetail(target));
            view.Host.Answer = request => view.Host.Load(
                request.WithSource(new SqlRowSampleSource(new SqlObjectStructure(new SqlObjectDetail(target, Loan().Columns)))));

            view.Show(declared);
            Assert.Equal(3, view.Grid.Items.Count);
            Assert.Contains("LoanNo", view.VisibleHeaders());
            Assert.DoesNotContain(WpfTest.Descendants<Button>(view.View), button =>
                button.IsVisible && AutomationProperties.GetName(button) == RowPreviewText.OpenQuery);

            // 每次讀回來都是新的一份；欄位一樣時留著使用者排好的次序。
            view.Sort("Amount");
            view.Type("LoanNo IN (SELECT LoanNo FROM #Picked)");
            view.Press(Key.Enter);
            Assert.Equal(2, view.Host.Requests.Count);
            Assert.NotNull(view.Grid.Columns.Single(column => column.Header.ToString() == "Amount").SortDirection);

            view.View.SetStructure(Loan());
            view.View.Present();
            view.View.SetStructure(declared);
            view.View.Present();
            Assert.Empty(view.Grid.Items);
            Assert.Equal(RowPreviewText.NotLoaded, view.Surface.State.Title);
        });
    }

    [Fact]
    public void 查詢視窗現在讀不了時說明原因_條件被擋時留著資料()
    {
        Run(view =>
        {
            var structure = new SqlObjectStructure(new SqlObjectDetail(
                new SqlObjectInfo(0, "", "#Loan", SqlObjectKind.TemporaryTable), Loan().Columns));
            view.Host.Answer = _ => SqlRowSampleResult.Failed(SqlRowSampleFailureKind.Unavailable, RowPreviewText.WindowBusy);
            view.Show(structure);
            Assert.Equal(RowPreviewText.WindowBusy, view.Surface.State.Detail);

            view.Host.Answer = null;
            view.Click(RowPreviewText.Retry);
            Assert.Equal(3, view.Grid.Items.Count);

            view.Host.Answer = _ => SqlRowSampleResult.Failed(SqlRowSampleFailureKind.ExpressionRefused, "有交易");
            view.Type("Amount = 1");
            view.Press(Key.Enter);
            Assert.Equal(3, view.Grid.Items.Count);
            Assert.Contains("有交易", view.Texts());

            // 逾時時不叫他改到新的查詢視窗：那裡沒有這張表。
            view.Host.Answer = _ => SqlRowSampleResult.Failed(SqlRowSampleFailureKind.Timeout, "逾時");
            view.Press(Key.Enter);
            Assert.Equal(RowPreviewText.TimedOut("2"), view.Surface.State.Detail);
        });
    }

    [Fact]
    public void 讀不到時說明原因並給得出下一步()
    {
        Run(view =>
        {
            view.Host.Answer = _ => SqlRowSampleResult.Failed(SqlRowSampleFailureKind.Timeout, "逾時");
            view.View.SetStructure(Loan());
            view.View.Open();
            Assert.Equal(RowPreviewText.TimedOut("5"), view.Surface.State.Detail);

            // 切走再切回來不會自己重試；逾時的查詢不該每看一眼就再跑一次。
            view.View.Open();
            Assert.Single(view.Host.Requests);

            view.Host.Answer = _ => SqlRowSampleResult.Failed(SqlRowSampleFailureKind.Denied, "SELECT 權限被拒");
            view.Click(RowPreviewText.Retry);
            Assert.Equal(SqlSurfaceKind.Denied, view.Surface.State.Kind);
            Assert.False(view.Surface.State.HasAction);

            view.Host.Answer = _ => null;
            view.Press(Key.Enter);
            Assert.Equal(PreviewText.NoConnection, view.Surface.State.Detail);
        });
    }

    /// <summary>抽樣沒找到不等於沒有；說清楚，並讓人按一下就整張找。</summary>
    [Fact]
    public void 抽樣沒找到時可以搜尋整張表()
    {
        Run(view =>
        {
            view.Host.IsLarge = true;
            view.Show(Loan());
            view.Host.Rows = Array.Empty<object?[]>();
            view.Type("Note = N'找不到'");
            view.Press(Key.Enter);
            Assert.Equal(RowPreviewText.NoMatchesInSample, view.Surface.State.Title);

            view.Click(RowPreviewText.SearchWhole);
            Assert.True(view.Host.Requests.Last().SearchWhole);
            Assert.Equal(RowPreviewText.NoMatches, view.Surface.State.Title);
            Assert.False(view.Surface.State.HasAction);
        });
    }

    [Fact]
    public void 空欄先收起_主索引鍵排最前面並釘住()
    {
        Run(view =>
        {
            view.Show(Loan());

            Assert.Equal(new[] { "LoanNo", "Status", "Amount" }, view.VisibleHeaders());
            Assert.Equal(1, view.Grid.FrozenColumnCount);

            view.Click(RowPreviewText.ShowEmptyColumns(1));
            Assert.Equal(new[] { "LoanNo", "Status", "Note", "Amount" }, view.VisibleHeaders());
            view.Click(RowPreviewText.HideEmptyColumns(1));
            Assert.Equal(3, view.VisibleHeaders().Count);
        });
    }

    /// <summary>照值排，不照字面；第三次按回到原本的次序。</summary>
    [Fact]
    public void 點抬頭照原始值排序()
    {
        Run(view =>
        {
            view.Show(Loan());
            var original = view.Column("Amount");

            view.Sort("Amount");
            Assert.Equal(new[] { "NULL", "20", "100" }, view.Column("Amount"));
            view.Sort("Amount");
            Assert.Equal(new[] { "100", "20", "NULL" }, view.Column("Amount"));
            view.Sort("Amount");
            Assert.Equal(original, view.Column("Amount"));
            Assert.Single(view.Host.Requests);
        });
    }

    [Fact]
    public void 複製與搜尋讀得到樣本的每一欄()
    {
        Run(view =>
        {
            view.Show(Loan());
            view.Sort("Amount");

            Assert.Equal(
                "LoanNo\tStatus\tAmount\r\n3\tNULL\tNULL\r\n1\tA\t20\r\n2\tA\t100",
                SqlDataGridText.Build(view.Grid, selectedOnly: false).TrimEnd());

            var hits = SqlDataGridText.CreateSearchIndex(view.Grid, view.Grid.Items).Match(new TextMatcher("100", TextMatchOptions.None));
            Assert.Single(hits);
        });
    }

    [Fact]
    public void 只看這個值會接在現有的條件後面()
    {
        Run(view =>
        {
            view.Show(Loan());
            view.Type("LoanNo > 0");
            view.OpenMenu("Status", row: 0);
            view.ClickMenu(RowPreviewText.MenuOnlyThis);
            Assert.Equal("LoanNo > 0 AND Status = 'A'", view.Input.Text);
            Assert.Equal("LoanNo > 0 AND Status = 'A'", view.Host.Requests.Last().Condition.Text);

            view.OpenMenu("Amount", row: 0);
            view.ClickMenu(RowPreviewText.MenuExclude);
            Assert.EndsWith(" OR Amount IS NULL)", view.Input.Text);
            Assert.Equal(3, view.Host.Requests.Count);
        });
    }

    [Fact]
    public void 雙擊看單筆_上一筆下一筆照畫面的次序()
    {
        Run(view =>
        {
            view.Show(Loan());
            view.Sort("Amount");
            view.OpenMenu("LoanNo", row: 0);
            view.ClickMenu(RowPreviewText.MenuOpenRecord);

            var record = view.View.VisibleGrid;
            Assert.NotSame(view.Grid, record);
            Assert.Equal(new[] { "3", "NULL", "NULL", "NULL" }, Values(record));
            Assert.Contains(RowPreviewText.RecordPosition(1, 3), view.Texts());

            view.Click(RowPreviewText.NextRecord);
            Assert.Equal(new[] { "1", "A", "NULL", "20" }, Values(record));

            Assert.True(view.View.HandleEscape());
            Assert.Same(view.Grid, view.View.VisibleGrid);
            Assert.False(view.View.HandleEscape());
        });

        static IEnumerable<string> Values(DataGrid grid) => grid.Items.Cast<SqlRowRecordView.Field>().Select(field => field.Text);
    }

    [Fact]
    public void 打欄名的一部分可以用Tab帶入()
    {
        Run(view =>
        {
            view.Show(Loan());
            view.Type("Sta");
            Assert.True(view.View.ConditionBar.IsSuggesting);

            view.Press(Key.Tab);
            Assert.Equal("Status", view.Input.Text);
            Assert.Equal(6, view.Input.CaretIndex);
            Assert.False(view.View.ConditionBar.IsSuggesting);

            // 說明也算；記不住代碼時直接打意思。
            view.Type("狀態");
            view.Press(Key.Tab);
            Assert.Equal("Status", view.Input.Text);
        });
    }

    /// <summary>送出的一定是眼前打的那一句，不被還開著的建議換掉。</summary>
    [Fact]
    public void Enter送出原文_Esc只收建議()
    {
        Run(view =>
        {
            view.Show(Loan());
            view.Type("LoanNo = 1 OR Sta");
            Assert.True(view.View.HandleEscape());
            Assert.False(view.View.ConditionBar.IsSuggesting);
            Assert.Equal("LoanNo = 1 OR Sta", view.Input.Text);

            view.Type("1 = 1 OR Amount");
            view.Press(Key.Enter);
            Assert.Equal("1 = 1 OR Amount", view.Input.Text);

            // 查詢視窗裡執行按的是 F5；在這裡按也是送出條件。
            view.Type("LoanNo = 2");
            view.Press(Key.F5);
            Assert.Equal("LoanNo = 2", view.Host.Requests.Last().Condition.Text);
        });
    }

    [Fact]
    public void 清除條件後重讀_還沒讀過就只清文字()
    {
        Run(view =>
        {
            view.View.SetStructure(Loan());
            view.View.Present();
            view.Type("LoanNo = 1");
            view.Click(RowPreviewText.ClearCondition);
            Assert.Equal("", view.Input.Text);
            Assert.Empty(view.Host.Requests);

            view.Type("LoanNo = 1");
            view.Press(Key.Enter);
            view.Click(RowPreviewText.ClearCondition);
            Assert.True(view.Host.Requests.Last().Condition.IsEmpty);
            Assert.Equal(2, view.Host.Requests.Count);
        });
    }

    [Fact]
    public void 開新查詢帶著目前的條件()
    {
        Run(view =>
        {
            view.Show(Loan());
            view.Type("WHERE LoanNo = 1");
            view.Click(RowPreviewText.OpenQuery);
            Assert.Equal("LoanNo = 1", view.Host.Opened!.Text);

            view.Type("LoanNo =");
            view.Host.Opened = null;
            view.Click(RowPreviewText.OpenQuery);
            Assert.Null(view.Host.Opened);
        });
    }

    /// <summary>各主題各留一份給人看；清單、建議、錯誤、沒有資料與單筆各是一種版面。</summary>
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    [InlineData("high-contrast")]
    public void 各種狀態在每個主題都畫得出來(string mode)
    {
        Run(view =>
        {
            view.UseTheme(mode);
            Save("not-loaded");

            view.Host.Rows = Enumerable.Range(1, 40).Select(index => new object?[]
            {
                10_000 + index, index % 9 == 0 ? null : "ABC".Substring(index % 3, 1), index % 5 == 0 ? "逾期\r\n已通知" : null, index * 37 % 500
            }).ToArray();
            view.Show(Loan());
            Save("rows");

            view.Type("LoanNo > 0 AND 狀");
            Save("suggestions");

            view.Type("Status = 'A' AND Due_Date >");
            view.Press(Key.Enter);
            Save("error");

            view.OpenMenu("LoanNo", row: 4);
            view.ClickMenu(RowPreviewText.MenuOpenRecord);
            Save("record");

            view.View.HandleEscape();
            view.Host.IsLarge = true;
            view.Host.Rows = Array.Empty<object?[]>();
            view.Type("Note LIKE N'%遺失%'");
            view.Press(Key.Enter);
            Save("no-matches");

            void Save(string state)
            {
                view.View.UpdateLayout();
                WpfTest.Pump(30);
                VisualOutput.Save(view.View, Harness.Width, Harness.Height, $"row-sample/{mode}-{state}", 144);
            }
        });
    }

    [Fact]
    public void 英文介面的按鈕與說明()
    {
        using (SqlText.Use(SqlLanguage.Find("en")!))
        {
            Assert.Equal("Data", RowPreviewText.Tab);
            Assert.Equal("Show empty columns (12)", RowPreviewText.ShowEmptyColumns(12));
            Assert.Equal("Row 1 of 1,200", RowPreviewText.RecordPosition(1, 1200));
        }
    }

    private static string ConditionPrefix => "條件寫法不對";

    private static SqlObjectStructure Loan(int objectId = 1, string name = "Loan", bool isPending = false) =>
        new(new SqlObjectDetail(
            new SqlObjectInfo(objectId, "dbo", name, SqlObjectKind.Table),
            new[]
            {
                Column("Status", "varchar", "狀態", maxLength: 10),
                Column("LoanNo", "int", isPrimaryKey: true),
                Column("Note", "nvarchar", "備註；逾期、遺失與賠償的處理經過\r\n都記在這裡，一次一行，不要刪掉前面的紀錄", maxLength: 100),
                Column("Amount", "int")
            }), structurePending: isPending);

    private static SqlColumnInfo Column(
        string name, string type, string? description = null, short maxLength = 0, bool isPrimaryKey = false) =>
        new(1, name, type, isNullable: !isPrimaryKey, isIdentity: false, isComputed: false, isPrimaryKey: isPrimaryKey,
            description: description, script: new SqlColumnScriptDetail(type, maxLength, 0, 0));

    private static void Run(Action<Harness> test) => WpfTest.Run(() =>
    {
        using var harness = new Harness();
        test(harness);
    });

    /// <summary>不連資料庫的宿主：每次要資料都回同一批列，或測試指定的失敗。</summary>
    private sealed class FakeHost : ISqlRowSampleHost
    {
        // 次序照樣本的欄位：主索引鍵在最前面。
        public object?[][] Rows { get; set; } =
        {
            new object?[] { 1, "A", null, 20 },
            new object?[] { 2, "A", null, 100 },
            new object?[] { 3, null, null, null }
        };

        /// <summary>有條件時只抽了一部分；要求整張找才看完。</summary>
        public bool IsLarge { get; set; }

        public List<SqlRowSampleRequest> Requests { get; } = new();

        public List<CancellationToken> Tokens { get; } = new();

        public Func<SqlRowSampleRequest, SqlRowSampleResult?>? Answer { get; set; }

        public TaskCompletionSource<SqlRowSampleResult?>? Pending { get; set; }

        public SqlRowCondition? Opened { get; set; }

        public Task<SqlRowSampleResult?> LoadAsync(SqlRowSampleRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Tokens.Add(cancellationToken);
            return Pending?.Task ?? Task.FromResult(Answer is { } answer ? answer(request) : Load(request));
        }

        public SqlRowSampleResult Load(SqlRowSampleRequest request) => SqlRowSampleResult.Loaded(new SqlRowSample(
            request,
            IsLarge && !request.SearchWhole ? SqlRowSampleScope.Random : SqlRowSampleScope.Whole,
            estimatedRows: null,
            Rows.Select(row => (object?[])row.Clone()).ToArray()));

        public string? OpenQuery(SqlObjectInfo target, SqlRowCondition condition)
        {
            Opened = condition;
            return null;
        }
    }

    private sealed class Harness : IDisposable
    {
        public const int Width = 720;

        public const int Height = 420;

        private readonly HwndSource _window;

        private readonly ThemeResourceSet _palette = new();

        public Harness()
        {
            var grids = new SqlStructureGrids(() => new ContextMenu());
            View = new SqlRowSampleView(grids, new SqlRowSampleHistory(), action => action()) { Host = Host };
            _window = new HwndSource(new HwndSourceParameters("資料預覽測試") { Width = Width, Height = Height, WindowStyle = 0 })
            {
                RootVisual = View
            };
            View.Resources.MergedDictionaries.Add(_palette.Resources);
            UseTheme("light");
            Grid = View.VisibleGrid;
            Surface = WpfTest.Descendants<SqlStateSurface>(View).Single();
        }

        public FakeHost Host { get; } = new();

        public SqlRowSampleView View { get; }

        public DataGrid Grid { get; }

        public SqlStateSurface Surface { get; }

        public TextBox Input => View.ConditionBar.Input;

        /// <summary>指令碼資源由面板掛上；這裡照主題的底色給一份，只夠看得出版面。</summary>
        public void UseTheme(string mode)
        {
            var colors = ThemePaletteTests.ColorsFor(mode);
            _palette.Update(colors);
            var resources = View.ConditionBar.ScriptHost.Resources;
            resources[ScriptResource.FontFamily] = new FontFamily("Consolas");
            resources[ScriptResource.FontSize] = 13.0;
            resources[ScriptResource.Background] = new SolidColorBrush(colors[ThemeBrush.WindowBackground]);
            resources[ScriptResource.Foreground] = new SolidColorBrush(colors[ThemeBrush.WindowForeground]);
            resources[ScriptResource.Keyword] = Brushes.CornflowerBlue;
            resources[ScriptResource.String] = Brushes.IndianRed;
            View.SetResourceReference(Control.BackgroundProperty, ThemeBrush.WindowBackground);
            View.UpdateLayout();
        }

        public void Show(SqlObjectStructure structure)
        {
            View.SetStructure(structure);
            View.Open();
            View.UpdateLayout();
        }

        /// <summary>選取整段再打字，與使用者一樣走平台的輸入事件；游標停在尾端。</summary>
        public void Type(string text)
        {
            Input.SelectAll();
            Input.RaiseEvent(new TextCompositionEventArgs(
                new TestKeyboardDevice(), new TextComposition(InputManager.Current, Input, text))
            {
                RoutedEvent = UIElement.TextInputEvent
            });
            Assert.Equal(text, Input.Text);
        }

        public void Press(Key key)
        {
            Input.RaiseEvent(new KeyEventArgs(new TestKeyboardDevice(), _window, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            View.UpdateLayout();
        }

        public void Click(string name)
        {
            View.UpdateLayout();
            var button = WpfTest.Descendants<Button>(View).Single(item =>
                item.IsVisible && AutomationProperties.GetName(item) == name);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            View.UpdateLayout();
        }

        public IReadOnlyList<string> Texts()
        {
            View.UpdateLayout();
            return WpfTest.Descendants<TextBlock>(View).Where(text => text.IsVisible).Select(text => text.Text).ToArray();
        }

        public IReadOnlyList<string> VisibleHeaders() => Grid.Columns
            .Where(column => column.Visibility == Visibility.Visible)
            .Select(column => column.Header.ToString()!)
            .ToArray();

        public IReadOnlyList<string> Column(string header)
        {
            var index = Grid.Columns.IndexOf(Find(header));
            return Grid.Items.Cast<SqlRowSampleItem>().Select(item => item[index].Text).ToArray();
        }

        public void Sort(string header)
        {
            View.UpdateLayout();
            var target = WpfTest.Descendants<DataGridColumnHeader>(Grid).Single(item => ReferenceEquals(item.Column, Find(header)));
            // 排序掛在抬頭自己的 OnClick 上，只送 Click 事件走不到。
            typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, null);
            View.UpdateLayout();
        }

        public void OpenMenu(string header, int row)
        {
            View.UpdateLayout();
            Grid.CurrentCell = new DataGridCellInfo(Grid.Items[row], Find(header));
            var constructor = typeof(ContextMenuEventArgs).GetConstructors(
                BindingFlags.Instance | BindingFlags.NonPublic)
                .Single(item => item.GetParameters().Length == 4);
            // 鍵盤的選單鍵：沒有滑鼠位置，作用在目前那一格。
            Grid.RaiseEvent((ContextMenuEventArgs)constructor.Invoke(new object[] { Grid, true, -1.0, -1.0 }));
        }

        public void ClickMenu(string header)
        {
            var item = Grid.ContextMenu.Items.OfType<MenuItem>().Single(candidate => Equals(candidate.Header, header));
            Assert.True(item.IsEnabled);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            View.UpdateLayout();
        }

        public void Dispose()
        {
            View.Dispose();
            _window.Dispose();
        }

        private DataGridColumn Find(string header) => Grid.Columns.Single(column => column.Header.ToString() == header);
    }
}
