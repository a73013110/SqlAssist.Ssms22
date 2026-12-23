using System;
using System.ComponentModel;
using System.Threading.Tasks;

namespace SqlAssist.Ssms22;

/// <summary>
/// 使用者在工具窗與對話框上按下去的動作的例外邊界：失敗寫進診斷紀錄，並交給那個視窗說出來。
/// </summary>
/// <remarks>
/// 與 <see cref="SqlAssistPlatformGuard"/> 分工：那一份接背景與平台回呼，失敗只退回替代值；
/// 使用者主動觸發的失敗要看得見，不把它轉成「成功但沒有資料」。取消是正常流程，兩邊都不回報。
/// 訊息放哪裡由視窗決定（通知或狀態列），所以這裡只收回報的方法。
/// </remarks>
[Localizable(false)]
internal static class SqlUserAction
{
    /// <param name="operation">寫進診斷紀錄的動作名稱，固定繁中。</param>
    /// <param name="report">把失敗原因說給使用者聽；視窗已收掉時由它自己決定不說。</param>
    public static async Task RunAsync([Localizable(false)] string operation, Func<Task> action, Action<string> report)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            SqlAssistDiagnostics.WriteAlways(operation + "失敗：" + error.Message);
            report(error.Message);
        }
    }

    public static void Run([Localizable(false)] string operation, Action action, Action<string> report) =>
        _ = RunAsync(operation, () => { action(); return Task.CompletedTask; }, report);
}
