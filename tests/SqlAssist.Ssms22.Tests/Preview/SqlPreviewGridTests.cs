using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using SqlAssist.Core.Matching;
using SqlAssist.Ssms22.Preview;
using SqlAssist.Ssms22.UI;
using Xunit;

namespace SqlAssist.Ssms22.Tests.Preview;

/// <summary>預覽共用的資料格：換行、行數與字數上限、欄寬、空欄與搜尋。</summary>
public sealed class SqlPreviewGridTests
{
    private const string LongText = "還書時要先檢查館藏的狀態，再決定要不要通知下一位預約的讀者；逾期的另外計算罰款，遺失的轉給採購重新購入。";

    [Fact]
    public void 長文字預設換行_最多四行_關掉開關就回到一行()
    {
        Run(harness =>
        {
            var grid = harness.Show(Rows(string.Concat(Enumerable.Repeat(LongText, 20))));
            var line = SqlAssistChrome.Metrics.LineHeight(SqlAssistChrome.DefaultMetrics.Body);
            Assert.Equal(line * 4, harness.Cell(grid, 1).ActualHeight);
            Assert.Equal(line, harness.Cell(grid, 0).ActualHeight);

            harness.Grids.SetWrap(false);
            harness.Layout();
            Assert.Equal(line, harness.Cell(grid, 1).ActualHeight);
            Assert.Equal(SqlAssistChrome.DefaultMetrics.RowHeight, harness.RowAt(grid).ActualHeight);
        });
    }

    /// <summary>平台不替原文的換行補省略號：照原樣排的話，切在換行上的後幾行沒有任何記號。</summary>
    [Fact]
    public void 原文的換行標成記號_全文仍在說明裡()
    {
        Run(harness =>
        {
            const string text = "逾期\r\n遺失\r\n毀損\r\n停借\r\n註銷";
            var grid = harness.Show(Rows(text));
            Assert.Equal("逾期 ↵遺失 ↵毀損 ↵停借 ↵註銷", harness.Cell(grid, 1).Text);
            Assert.Equal(text, harness.Cell(grid, 1).SourceText);
            Assert.Equal(SqlAssistChrome.DefaultMetrics.RowHeight, harness.RowAt(grid).ActualHeight);

            harness.Grids.SetMatcher(new TextMatcher("遺失", TextMatchOptions.None));
            harness.Layout();
            Assert.Equal("逾期 ↵遺失 ↵毀損 ↵停借 ↵註銷", harness.Cell(grid, 1).Text);
        });
    }

    [Fact]
    public void 放得下一行的列不因為預設換行而變高()
    {
        Run(harness =>
        {
            var grid = harness.Show(Rows("狀態"));
            Assert.Equal(SqlAssistChrome.DefaultMetrics.RowHeight, harness.RowAt(grid).ActualHeight);
        });
    }

    /// <summary>排版的成本跟著字數走，與看得見幾行無關；全文仍要讀得到、找得到。</summary>
    [Fact]
    public void 太長的文字只排前面一段_搜尋與說明仍是全文()
    {
        Run(harness =>
        {
            var text = new string('x', 5000) + "Lib_Reader";
            var grid = harness.Show(Rows(text));
            var cell = harness.Cell(grid, 1);
            Assert.True(cell.Text.Length <= 1001);
            Assert.EndsWith("…", cell.Text);
            Assert.Equal(text, cell.SourceText);
            Assert.IsType<ToolTip>(cell.ToolTip);

            harness.Grids.SetMatcher(new TextMatcher("Lib_Reader", TextMatchOptions.None));
            Assert.Equal(1, grid.HitCount);
        });
    }

    [Fact]
    public void 空的一格沒有說明框()
    {
        Run(harness =>
        {
            var grid = harness.Show(new[] { new Row("Loan", "x"), new Row("Copy", "") });
            Assert.Null(harness.Cell(grid, 1, row: 1).ToolTip);
        });
    }

    /// <summary>少算一點，剛好放得下的字會變成省略號；多算太多，窄的預覽就少看一欄。</summary>
    [Theory]
    [InlineData("LoanNo_2024")]
    [InlineData("館藏代碼")]
    [InlineData("WiWiWi 借閱 _ijl@#%")]
    [InlineData("Ταυτότητα Ĝř")]
    public void 欄寬剛好放得下內容(string text)
    {
        Run(harness =>
        {
            foreach (var size in new[] { 10.0, 12, 16, 22 })
            {
                harness.Grids.SetMetrics(new SqlAssistChrome.Metrics(size));
                var grid = harness.Show(new[] { new Row(text, "x") });
                var cell = harness.Cell(grid, 0);
                var needed = new TextBlock { Text = text, FontFamily = cell.FontFamily, FontSize = cell.FontSize };
                needed.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.InRange(cell.ActualWidth, needed.DesiredSize.Width, needed.DesiredSize.Width + 12);
            }
        });
    }

    [Fact]
    public void 使用者拖過的欄寬換了資料也留著()
    {
        Run(harness =>
        {
            var grid = harness.Show(Rows("狀態"));
            var before = grid.Control.Columns[1].ActualWidth;
            grid.Control.Columns[0].Width = 321;
            grid.SetRows(Rows(LongText));
            harness.Layout();
            Assert.Equal(321, grid.Control.Columns[0].ActualWidth);
            Assert.True(grid.Control.Columns[1].ActualWidth > before);
            Assert.True(grid.Control.Columns[1].ActualWidth <= SqlPreviewColumn.TextWidth);
        });
    }

    [Fact]
    public void 換資料與換欄之後不留上一份的篩選()
    {
        Run(harness =>
        {
            var grid = harness.Show(new[] { new Row("Loan", "借閱"), new Row("Copy", "館藏") });
            harness.Grids.SetMatcher(new TextMatcher("借閱", TextMatchOptions.None));
            Assert.Equal(1, grid.HitCount);
            Assert.Single(grid.Control.Items);

            grid.SetRows(new[] { new Row("Loan", "借閱"), new Row("Overdue", "借閱逾期"), new Row("Copy", "館藏") });
            Assert.Equal(2, grid.HitCount);
            Assert.Equal(2, grid.Control.Items.Count);

            // 看不見的欄不該讓一列莫名其妙地留下來。
            grid.ShowColumns(index => index == 0);
            Assert.Equal(0, grid.HitCount);

            harness.Grids.SetMatcher(null);
            Assert.Null(grid.HitCount);
            Assert.Equal(3, grid.Control.Items.Count);

            // 搜尋途中才建的那一張也要照同一個搜尋字。
            harness.Grids.SetMatcher(new TextMatcher("館藏", TextMatchOptions.None));
            Assert.Equal(1, harness.Show(new[] { new Row("Copy", "館藏"), new Row("Loan", "借閱") }).HitCount);
        });
    }

    [Fact]
    public void 換一組欄位時回到最左邊()
    {
        Run(harness =>
        {
            var grid = harness.Grids.Create(Wide("Loan"));
            grid.SetRows(Rows("狀態"));
            harness.Place(grid);
            var viewer = WpfTest.Descendants<ScrollViewer>(grid.Control).First();
            viewer.ScrollToHorizontalOffset(500);
            harness.Layout();
            Assert.Equal(500, viewer.HorizontalOffset);

            grid.SetColumns(Wide("Copy"));
            grid.SetRows(Rows("狀態"));
            harness.Layout();
            Assert.Equal(0, viewer.HorizontalOffset);

            static SqlPreviewColumn[] Wide(string name) => Enumerable.Range(0, 40)
                .Select(index => new SqlPreviewColumn(name + index, nameof(Row.Name))).ToArray();
        });
    }

    /// <summary>平台自己產生的 Tooltip 不折行，長說明會排成一行、超出螢幕就看不到。</summary>
    [Fact]
    public void 滑鼠停留看得到折行的全文()
    {
        Run(harness =>
        {
            var cell = harness.Cell(harness.Show(Rows(LongText + LongText)), 1);
            var toolTip = Assert.IsType<ToolTip>(cell.ToolTip);
            toolTip.PlacementTarget = cell;
            toolTip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.Equal(LongText + LongText, toolTip.Content);
            Assert.InRange(toolTip.DesiredSize.Width, 100, 520);
            Assert.True(toolTip.DesiredSize.Height > 40);
        });
    }

    [Fact]
    public void 整欄都空的收掉_有內容時再長回來()
    {
        Run(harness =>
        {
            var grid = harness.Show(Rows(""));
            Assert.Equal(Visibility.Collapsed, grid.Control.Columns[1].Visibility);
            grid.SetRows(Rows("狀態"));
            Assert.Equal(Visibility.Visible, grid.Control.Columns[1].Visibility);
        });
    }

    /// <summary>說明再長、原文自己帶換行，抬頭都不佔超過兩行；名稱仍是同一排。</summary>
    [Fact]
    public void 抬頭的說明最多兩行()
    {
        Run(harness =>
        {
            var grid = harness.Grids.Create(
                Caption("Status", LongText), Caption("Branch", "館別"), Caption("Note", null));
            grid.SetRows(Rows("狀態"));
            harness.Place(grid);

            var headers = WpfTest.Descendants<DataGridColumnHeader>(grid.Control).Where(header => header.Column is not null).ToArray();
            var line = SqlAssistChrome.Metrics.LineHeight(SqlAssistChrome.DefaultMetrics.ColumnHeader);
            var details = headers.Select(header => WpfTest.Descendants<TextBlock>(header).ElementAt(1)).ToArray();
            Assert.Equal(line * 2, details[0].ActualHeight);
            Assert.Equal(line, details[1].ActualHeight);
            Assert.False(details[2].IsVisible);

            var tops = headers.Select(header => WpfTest.Descendants<TextBlock>(header).First()
                .TranslatePoint(default, grid.Control).Y).Distinct();
            Assert.Single(tops);

            static SqlPreviewColumn Caption(string name, string? detail) => new(name, nameof(Row.Text), SqlPreviewColumn.TextWidth)
            {
                Caption = new SqlGridHeader(name, detail, name)
            };
        });
    }

    private static Row[] Rows(string text) => new[] { new Row("Loan", text) };

    private static void Run(Action<Harness> test) => WpfTest.Run(() =>
    {
        using var harness = new Harness();
        test(harness);
    });

    private sealed class Row
    {
        public Row(string name, string text)
        {
            Name = name;
            Text = text;
        }

        public string Name { get; }

        public string Text { get; }
    }

    private sealed class Harness : IDisposable
    {
        private readonly Border _root = new();
        private readonly HwndSource _window;

        public Harness()
        {
            _window = new HwndSource(new HwndSourceParameters("預覽資料格測試") { Width = 720, Height = 420, WindowStyle = 0 })
            {
                RootVisual = _root
            };
            TextOptions.SetTextFormattingMode(_root, TextFormattingMode.Ideal);
        }

        public SqlStructureGrids Grids { get; } = new(() => new ContextMenu());

        public SqlPreviewGrid Show(IReadOnlyList<Row> rows)
        {
            var grid = Grids.Create(
                ("名稱", nameof(Row.Name)),
                new SqlPreviewColumn("說明", nameof(Row.Text), SqlPreviewColumn.TextWidth, optional: true));
            grid.SetRows(rows);
            Place(grid);
            return grid;
        }

        public void Place(SqlPreviewGrid grid)
        {
            _root.Child = grid.Control;
            Layout();
        }

        public void Layout()
        {
            _root.UpdateLayout();
            WpfTest.Pump(10);
            _root.UpdateLayout();
        }

        public DataGridRow RowAt(SqlPreviewGrid grid, int index = 0) =>
            (DataGridRow)grid.Control.ItemContainerGenerator.ContainerFromIndex(index);

        public SqlHighlightText Cell(SqlPreviewGrid grid, int column, int row = 0) =>
            WpfTest.Descendants<SqlHighlightText>(RowAt(grid, row)).ElementAt(column);

        public void Dispose() => _window.Dispose();
    }
}
