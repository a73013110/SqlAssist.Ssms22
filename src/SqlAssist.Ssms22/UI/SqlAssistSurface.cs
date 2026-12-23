using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SqlAssist.Ssms22.UI;

/// <summary>工具窗與對話框共用的底：主題資源、介面字型與字距、前景背景，以及整個畫面共用的按鍵。</summary>
/// <remarks>
/// 與 <see cref="SqlAssistChrome"/> 分開的理由同 <see cref="SqlAssistDialogs"/>：這裡要向 SSMS 取主題資源。
/// 各自設定的時候工具窗漏了字距模式，同一個字級在工具窗與對話框寬窄不同。
/// </remarks>
internal static class SqlAssistSurface
{
    /// <summary>停駐時的最小寬度；再窄篩選列就排不下。</summary>
    private const double MinToolWindowWidth = 300;

    public static void Apply(Control surface)
    {
        VsThemeBrushes.Apply(surface);
        surface.FontFamily = SqlAssistChrome.InterfaceFont;
        surface.FontSize = SqlAssistChrome.DefaultMetrics.Body;
        surface.SetResourceReference(Control.BackgroundProperty, ThemeBrush.WindowBackground);
        surface.SetResourceReference(Control.ForegroundProperty, ThemeBrush.WindowForeground);
        // 字距交給排版而不是像素對齊，小字級下才不會忽寬忽窄；不設的話工具窗沿用殼層的像素對齊。
        TextOptions.SetTextFormattingMode(surface, TextFormattingMode.Ideal);
    }

    /// <inheritdoc cref="FocusOnFind"/>
    public static void ApplyToolWindow(Control surface, [Localizable(false)] string operation, Func<UIElement?> findTarget)
    {
        Apply(surface);
        surface.MinWidth = MinToolWindowWidth;
        FocusOnFind(surface, operation, findTarget);
    }

    /// <summary>Ctrl+F 把焦點放到搜尋框；工具窗與帶搜尋的對話框同一個按鍵。</summary>
    /// <param name="findTarget">Ctrl+F 要把焦點放到哪個搜尋框；目前的頁面沒有搜尋框時回 null，按鍵照常往下傳。</param>
    public static void FocusOnFind(Control surface, [Localizable(false)] string operation, Func<UIElement?> findTarget)
    {
        surface.PreviewKeyDown += (_, e) => SqlAssistPlatformGuard.Run(operation, () =>
        {
            if (e.Key != Key.F || e.KeyboardDevice.Modifiers != ModifierKeys.Control || findTarget() is not { } target) return;
            target.Focus();
            e.Handled = true;
        });
    }
}
