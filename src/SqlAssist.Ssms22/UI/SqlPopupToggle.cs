using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;

namespace SqlAssist.Ssms22.UI;

/// <summary>
/// 開著面板或選單的那一顆按鈕再按一次是收起來，不是收了又開。
/// </summary>
/// <remarks>
/// <see cref="Popup"/>（<c>StaysOpen=false</c>）與 <see cref="ContextMenu"/> 在滑鼠<b>按下</b>時就把自己關掉，
/// 同一次按下接著才輪到底下的按鈕，放開時的 <c>Click</c> 於是又把它打開。使用者看到的是閃一下，
/// 而那顆按鈕怎麼按都收不掉它。到了 <c>Click</c> 才問 <c>IsOpen</c> 沒有用，那時一定已經是關的。
///
/// 判斷綁在 <c>IsOpen</c> 而不是 <c>Closed</c>：後者要等視窗真的收掉才發，已經晚於這一次按下。
/// 按下以按鈕取得滑鼠捕捉為準，預覽事件不會走到按鈕——按下的當時它還被面板的捕捉擋著。
/// </remarks>
internal sealed class SqlPopupToggle : DependencyObject
{
    private static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        "IsOpen", typeof(bool), typeof(SqlPopupToggle),
        new PropertyMetadata(false, (target, args) => ((SqlPopupToggle)target).OnIsOpenChanged((bool)args.NewValue)));

    private static readonly DependencyProperty WatcherProperty = DependencyProperty.RegisterAttached(
        "Watcher", typeof(SqlPopupToggle), typeof(SqlPopupToggle));

    private readonly DependencyObject _popup;

    /// <summary>面板在目前這一輪輸入裡關掉了。</summary>
    private bool _justClosed;

    /// <summary>按鈕上正在進行的這一次按下，就是關掉面板的那一次。</summary>
    private bool _closedByPress;

    private SqlPopupToggle(ButtonBase anchor, DependencyObject popup)
    {
        _popup = popup;
        BindingOperations.SetBinding(this, IsOpenProperty, new Binding(nameof(Popup.IsOpen)) { Source = popup, Mode = BindingMode.OneWay });
        anchor.GotMouseCapture += (_, _) => _closedByPress = _justClosed;
        // 捕捉在 Click 之前就放開了，所以延到這一輪輸入之後才清；拖到外面放開、沒有 Click 的那一次也清得掉。
        anchor.LostMouseCapture += (_, _) => AfterThisInput(() => _closedByPress = false);
    }

    /// <summary>
    /// 這一次 <c>Click</c> 的按下已經把面板關掉了；是的話就不要再打開。
    /// </summary>
    /// <remarks>
    /// 每次打開之前都要問：第一次問的時候才開始盯著這一對，而第一次打開之前不可能有東西要關。
    /// </remarks>
    /// <param name="popup"><see cref="Popup"/> 或 <see cref="ContextMenu"/>。</param>
    public static bool ClosedByThisPress(ButtonBase anchor, DependencyObject popup)
    {
        if (anchor is null) throw new ArgumentNullException(nameof(anchor));
        if (popup is null) throw new ArgumentNullException(nameof(popup));

        if (anchor.GetValue(WatcherProperty) is SqlPopupToggle watcher && ReferenceEquals(watcher._popup, popup))
        {
            return watcher._closedByPress;
        }

        anchor.SetValue(WatcherProperty, new SqlPopupToggle(anchor, popup));
        return false;
    }

    private void OnIsOpenChanged(bool isOpen)
    {
        _justClosed = !isOpen;
        if (_justClosed) AfterThisInput(() => _justClosed = false);
    }

    private void AfterThisInput(Action action) => Dispatcher.BeginInvoke(DispatcherPriority.Input, action);
}
