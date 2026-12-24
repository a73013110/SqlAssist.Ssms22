using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using SqlAssist.Ssms22.UI;
using Xunit;

namespace SqlAssist.Ssms22.Tests.UI;

/// <summary>資料格的文字欄：帶換行的值顯示時看得出後面還有，編輯時每一行都看得到。</summary>
public sealed class SqlTextColumnTests
{
    private const string TwoLines = "讀者身份別\r\n此資料表不開放維護";

    [Fact]
    public void 顯示時收成一段並標出換行_列高不變()
    {
        Run(TwoLines, harness =>
        {
            var text = WpfTest.Descendants<SqlHighlightText>(harness.Row).Last();
            Assert.Equal("讀者身份別 ↵此資料表不開放維護", text.Text);
            Assert.Equal(TwoLines, text.SourceText);
            Assert.Equal(SqlAssistChrome.DefaultMetrics.RowHeight, harness.Row.ActualHeight);
        });
    }

    [Fact]
    public void 編輯時整段展開_列跟著長高()
    {
        Run(TwoLines, harness =>
        {
            var box = harness.BeginEdit();
            Assert.Equal(TwoLines, box.Text);
            Assert.Equal(2, box.LineCount);
            Assert.Equal(0, box.GetFirstVisibleLineIndex());
            Assert.Equal(1, box.GetLastVisibleLineIndex());
            Assert.True(harness.Row.ActualHeight > SqlAssistChrome.DefaultMetrics.RowHeight);
        });
    }

    [Fact]
    public void 只有一行的值進入編輯時列高不變()
    {
        Run("讀者身份別", harness =>
        {
            harness.BeginEdit();
            Assert.Equal(SqlAssistChrome.DefaultMetrics.RowHeight, harness.Row.ActualHeight);
        });
    }

    /// <summary>全選會捲到最後一行；停在那裡的話，看到的又是另一句。</summary>
    [Fact]
    public void 太長的值長到上限為止_從第一行看起()
    {
        Run(string.Join("\r\n", Enumerable.Range(1, 30).Select(line => "第 " + line + " 行")), harness =>
        {
            var box = harness.BeginEdit();
            Assert.Equal(0, box.GetFirstVisibleLineIndex());
            Assert.InRange(box.GetLastVisibleLineIndex(), SqlAssistChrome.CellEditorLines - 2, SqlAssistChrome.CellEditorLines);
        });
    }

    [Fact]
    public void Enter確認而不是換行()
    {
        Run(TwoLines, harness =>
        {
            var box = harness.BeginEdit();
            box.Text += "！";
            harness.Press(box, Key.Enter);
            Assert.Equal(TwoLines + "！", harness.Item.Text);
            Assert.Empty(WpfTest.Descendants<TextBox>(harness.Row));
        });
    }

    /// <summary>單行輸入欄貼上時從第一個換行截斷，後面的字安靜地不見。</summary>
    [Fact]
    public void 編輯時收得下換行()
    {
        Run("讀者身份別", harness =>
        {
            var box = harness.BeginEdit();
            Assert.True(box.AcceptsReturn);
            box.CaretIndex = box.Text.Length;
            // 沒有鍵盤焦點時這個指令直接忽略，而平行跑的測試隨時會把焦點帶到別的視窗。
            // 取得焦點與執行之間不讓 Dispatcher 跑，焦點就不會在中途被拿走。
            Keyboard.Focus(box);
            EditingCommands.EnterLineBreak.Execute(null, box);
            box.SelectedText = "此資料表不開放維護";
            Assert.Equal(TwoLines, box.Text);

            var alt = box.InputBindings.OfType<KeyBinding>().Single(binding => binding.Modifiers == ModifierKeys.Alt);
            Assert.Same(EditingCommands.EnterLineBreak, alt.Command);
        });
    }

    private static void Run(string text, Action<Harness> test) => WpfTest.Run(() =>
    {
        using var harness = new Harness(text);
        test(harness);
    });

    private sealed class Item
    {
        public string Name { get; set; } = "Lib_Reader";

        public string Text { get; set; } = "";
    }

    private sealed class Harness : IDisposable
    {
        private readonly HwndSource _window;
        private readonly DataGrid _grid = SqlAssistChrome.CreateDataGrid(SqlAssistChrome.DefaultMetrics);

        public Harness(string text)
        {
            Item = new Item { Text = text };
            _grid.Columns.Add(SqlAssistChrome.CreateTextColumn("名稱", nameof(SqlTextColumnTests.Item.Name), new DataGridLength(120)));
            _grid.Columns.Add(SqlAssistChrome.CreateTextColumn("說明", nameof(SqlTextColumnTests.Item.Text), new DataGridLength(400), editable: true));
            _grid.ItemsSource = new[] { Item, new Item() };
            _window = new HwndSource(new HwndSourceParameters("文字欄測試") { Width = 640, Height = 420, WindowStyle = 0 })
            {
                RootVisual = _grid
            };
            Layout();
        }

        public Item Item { get; }

        public DataGridRow Row => (DataGridRow)_grid.ItemContainerGenerator.ContainerFromIndex(0);

        public TextBox BeginEdit()
        {
            _grid.CurrentCell = new DataGridCellInfo(Item, _grid.Columns[1]);
            Assert.True(_grid.BeginEdit());
            Layout();
            return Assert.Single(WpfTest.Descendants<TextBox>(Row));
        }

        public void Press(UIElement target, Key key)
        {
            target.RaiseEvent(new KeyEventArgs(new TestKeyboardDevice(), _window, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
            Layout();
        }

        public void Dispose() => _window.Dispose();

        private void Layout()
        {
            _grid.UpdateLayout();
            WpfTest.Pump(30);
            _grid.UpdateLayout();
        }
    }
}
