using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using SqlAssist.Ssms22.Editor;
using Xunit;

namespace SqlAssist.Ssms22.Tests.Editor;

/// <remarks>
/// 斷言數的是事件而不是文字的變化：重送用的是真正的鍵盤裝置，跑測試的人剛好按著 Ctrl 時
/// Backspace 會刪掉一整個字，事件次數則不受影響。這裡也不能建立 <see cref="TestKeyboardDevice"/>，
/// 每個鍵盤裝置都會自己掛上輸入管線、各升級一次 <c>KeyDown</c>。
/// </remarks>
public sealed class KeyReplayTests
{
    [Theory]
    [InlineData(Key.Back)]
    [InlineData(Key.Delete)]
    [InlineData(Key.Left)]
    [InlineData(Key.Right)]
    [InlineData(Key.Up)]
    [InlineData(Key.Down)]
    [InlineData(Key.Home)]
    [InlineData(Key.End)]
    [InlineData(Key.PageUp)]
    [InlineData(Key.PageDown)]
    [InlineData(Key.Enter)]
    [InlineData(Key.Tab)]
    [InlineData(Key.Escape)]
    [InlineData(Key.F5)]
    public void 重送一次按鍵通道與冒泡各只走一次(Key key)
    {
        Assert.Equal(
            new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent },
            Press(key, handlePreview: false));
    }

    [Fact]
    public void 通道階段處理掉的按鍵不再冒泡()
    {
        Assert.Equal(new[] { Keyboard.PreviewKeyDownEvent }, Press(Key.Enter, handlePreview: true));
    }

    private static IReadOnlyList<RoutedEvent> Press(Key key, bool handlePreview)
    {
        var events = new List<RoutedEvent>();
        WpfTest.Run(() =>
        {
            var input = new TextBox { Text = "CopyNo = 1", CaretIndex = 5, AcceptsReturn = true };
            var scope = new StackPanel();
            scope.Children.Add(input);
            scope.Children.Add(new TextBox());
            using var window = new HwndSource(new HwndSourceParameters("按鍵重送測試") { Width = 200, Height = 80, WindowStyle = 0 })
            {
                RootVisual = scope
            };
            scope.UpdateLayout();
            Assert.Same(input, Keyboard.Focus(input));

            // 文字方塊會把自己處理掉的 KeyDown 標成已處理，那一次也要算。
            scope.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler((_, args) =>
            {
                Assert.Equal(key, args.Key);
                Assert.Same(input, args.OriginalSource);
                events.Add(args.RoutedEvent);
                args.Handled = handlePreview;
            }));
            scope.AddHandler(Keyboard.KeyDownEvent, new KeyEventHandler((_, args) => events.Add(args.RoutedEvent)), handledEventsToo: true);

            KeyReplay.Press(scope, key);
        });
        return events;
    }
}
