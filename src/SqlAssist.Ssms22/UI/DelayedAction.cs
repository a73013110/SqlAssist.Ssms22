using System;
using System.ComponentModel;
using System.Windows.Threading;

namespace SqlAssist.Ssms22.UI;

/// <summary>
/// 等一段時間都沒有新動靜才在 UI 執行緒做一次；期間再叫一次就重新計時。
/// </summary>
/// <remarks>
/// <see cref="DispatcherTimer"/> 會一直重複，到期要自己先停；它的 Tick 又是派送佇列上的工作，
/// 丟出來的例外沒有人接，會一路浮到 SSMS。各處自己寫的時候兩件事都漏過，所以收在這裡。
/// 停頓多長見 <see cref="SqlAssistChrome.Debounce"/>。
/// </remarks>
internal sealed class DelayedAction
{
    private readonly DispatcherTimer _timer;

    /// <param name="operation">寫進紀錄的操作名稱。</param>
    public DelayedAction(
        Dispatcher dispatcher,
        TimeSpan delay,
        [Localizable(false)] string operation,
        Action work,
        DispatcherPriority priority = DispatcherPriority.Background)
    {
        if (work is null) throw new ArgumentNullException(nameof(work));

        _timer = new DispatcherTimer(priority, dispatcher) { Interval = delay };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            SqlAssistPlatformGuard.Run(operation, work);
        };
    }

    /// <summary>正在等，還沒做。</summary>
    public bool IsPending => _timer.IsEnabled;

    /// <summary>從現在起重新計時。</summary>
    public void Restart()
    {
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>從現在起改等這麼久；停頓由設定決定的呼叫端用。</summary>
    public void Restart(TimeSpan delay)
    {
        _timer.Stop();
        _timer.Interval = delay;
        _timer.Start();
    }

    /// <summary>不做了；沒有在等時什麼都不發生。</summary>
    public void Cancel() => _timer.Stop();
}
