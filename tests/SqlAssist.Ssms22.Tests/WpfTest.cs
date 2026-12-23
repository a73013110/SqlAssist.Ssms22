using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Tests;

internal static class WpfTest
{
    /// <summary>宿主影像的替身：看得見的灰塊，<c>Tag</c> 是要求的圖示。</summary>
    /// <remarks>
    /// 工廠是行程共用的，測試類別平行跑：各類別各接一份的那一版，畫不出東西的替身偶爾蓋掉
    /// 別人的，量圖示中心的測試就跟著偶發失敗。所有測試用同一份，而且不在中途換掉。
    /// </remarks>
    static WpfTest() => SqlIconImage.Factory =
        icon => new Border { Width = 16, Height = 16, Background = Brushes.Gray, Tag = icon };

    public static void Run(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                // 測試不能吞掉背景執行緒的斷言，必須回傳原堆疊讓執行器判定失敗。
                failure = exception;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>視覺樹上某一種元素，深度優先；量測過才長得出樣板裡的東西。</summary>
    public static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    /// <summary>讓 Dispatcher 真的跑一段時間；計時器與動畫不推進就不會有結果。</summary>
    public static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>讓 Dispatcher 跑到條件成立；一直不成立時停在上限，由呼叫端的斷言說出差在哪裡。</summary>
    /// <remarks>
    /// 動畫的時鐘跟著算繪走。機器忙的時候等一段固定時間會停在半路，那不是動畫錯了。
    /// </remarks>
    public static void PumpUntil(Func<bool> condition, int limitMilliseconds = 5000)
    {
        var watch = Stopwatch.StartNew();

        while (!condition() && watch.ElapsedMilliseconds < limitMilliseconds)
        {
            Pump(20);
        }
    }
}
