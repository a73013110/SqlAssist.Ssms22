using System;
using System.Windows;
using System.Windows.Input;

namespace SqlAssist.Ssms22.Editor;

/// <summary>
/// 把一次按鍵重新丟進 WPF 的輸入管線，結果與使用者真的按下去相同。
/// </summary>
/// <remarks>
/// 只推通道階段（<c>PreviewKeyDown</c>），<b>不自己補冒泡</b>：真正的按鍵也是這樣進來的，沒有人在
/// 通道階段處理掉時，鍵盤裝置會接著推 <c>KeyDown</c>，已處理就停在那裡。再補一次冒泡的症狀是
/// 每個鍵做兩遍——Backspace 刪兩個字、方向鍵走兩格、Tab 跳過一個控制項；而只推 <c>KeyDown</c>
/// 則是掛在 <c>PreviewKeyDown</c> 的 ↑↓／Enter／Esc 收不到。
/// </remarks>
internal static class KeyReplay
{
    /// <param name="scope">鍵盤焦點已經在它裡面；按鍵落在焦點上，不是落在它身上。</param>
    public static void Press(UIElement scope, Key key)
    {
        if (PresentationSource.FromVisual(scope) is { } source)
        {
            InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            });
        }
    }
}
