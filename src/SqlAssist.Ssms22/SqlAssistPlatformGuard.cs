using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using SqlAssist.Core.Notifications;

namespace SqlAssist.Ssms22;

/// <summary>
/// 平台呼叫進來的那一層邊界，一律不讓例外跑出去。
/// </summary>
/// <remarks>
/// MEF 的建立方法、編輯器事件、按鍵處理常式與排進派送佇列的工作都由 SSMS 直接呼叫，
/// 例外從這些地方跑出去的下場不是擴充失效就是使用者眼前跳出錯誤對話框——而症狀通常是
/// 「整個查詢視窗打不開」或「Tab 突然不能按」，跟真正的錯誤看起來毫無關係。
/// 每一個入口各寫一次 try／catch 的問題不在重複，在於新增一個 handler 時
/// 很容易忘記寫，而忘記寫不會有任何徵兆。
///
/// 邊界的行為分成三族，選錯的症狀各不相同：
///
/// <list type="bullet">
/// <item><see cref="Run(string, Action)"/> 一族：不該發生的失敗，一律留下完整堆疊，並送一則失敗通知。</item>
/// <item><see cref="Probe{T}(string, Func{T}, T)"/> 一族：向平台問一件可有可無的事
/// （佈景筆刷、DPI、游標位置、預先載入的中繼資料），失敗是預期內的，只在詳細診斷
/// 打開時記一行。用 Run 記的話，這些每秒都可能失敗一次的呼叫會把紀錄檔灌滿，
/// 真正的錯誤就埋在裡面找不到了。</item>
/// <item><see cref="Begin(string, Func{Task}, NotificationKind, NotificationOrigin, NotificationLevel, string, string)"/>
/// 一族：沒有人會去接結果的背景工作，整批追蹤成一則通知。</item>
/// </list>
///
/// 取消一律當成正常結束：這條路上的取消不是編輯器關閉就是平台換了下一輪，
/// 兩者都是「這一輪什麼都不做」。唯一的例外是
/// <see cref="RunPropagatingCancellation{T}"/>，理由寫在那裡。
///
/// 只給平台邊界用。Core 與 Metadata 的商業邏輯錯誤該讓它浮出來，
/// 吞掉之後就只剩「功能安靜地不作用」這一種症狀。
/// 需要讓使用者看見的失敗也不走這裡——工具選單的命令、預覽視窗的狀態列與
/// Snippet 管理員都要把原因顯示出來，而訊息一句一句都不一樣。
/// </remarks>
internal static class SqlAssistPlatformGuard
{
    /// <param name="operation">寫進紀錄的操作名稱，例如「更新萬用字元提示」。</param>
    public static void Run([Localizable(false)] string operation, Action work)
    {
        try
        {
            work();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            Fail(operation, exception);
        }
    }

    /// <param name="fallback">失敗時回傳的值，必須是「這一輪什麼都不做」的意思。</param>
    public static T Run<T>([Localizable(false)] string operation, Func<T> work, T fallback)
    {
        try
        {
            return work();
        }
        catch (OperationCanceledException)
        {
            return fallback;
        }
        catch (Exception exception)
        {
            Fail(operation, exception);
            return fallback;
        }
    }

    /// <inheritdoc cref="Run{T}(string, Func{T}, T)"/>
    public static async Task<T> RunAsync<T>([Localizable(false)] string operation, Func<Task<T>> work, T fallback)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return fallback;
        }
        catch (Exception exception)
        {
            Fail(operation, exception);
            return fallback;
        }
    }

    /// <summary>
    /// 背景跑一段判斷，不開通知。
    /// </summary>
    /// <remarks>
    /// 給游標停手、打一個字就跑一次的詞法判斷：它本身不花什麼，而且多半的結論是
    /// 「這一輪什麼都不做」。包成 <see cref="Begin(string, Func{Task}, NotificationKind, NotificationOrigin, NotificationLevel, string, string)"/>
    /// 的話，每停一次手就冒一列「已完成」，看起來像是一直在跑什麼重的東西。
    /// 判斷之後真的做了事，由做事的那一段自己回報；底下的中繼資料查詢也有自己的通知。
    /// </remarks>
    public static async Task RunAsync([Localizable(false)] string operation, Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            Fail(operation, exception);
        }
    }

    /// <summary>
    /// 同 <see cref="Run{T}(string, Func{T}, T)"/>，但把取消還給平台。
    /// </summary>
    /// <param name="fallback">
    /// 替代值等到真的失敗才算。這一族的替代值往往本身就要走一趟完整清單，
    /// 傳值的話每一次成功也要先付一次——那是使用者每按一個鍵就白付一次。
    /// </param>
    /// <remarks>
    /// 只有一種情形要這樣做：平台開了一個非同步工作，並且靠回傳的 Task 是不是
    /// 取消狀態來判斷這一輪的結果作廢。吞掉取消再回傳替代值，
    /// 等於把一份已經過期的內容交回去當成有效答案。
    /// </remarks>
    public static T RunPropagatingCancellation<T>([Localizable(false)] string operation, Func<T> work, Func<T> fallback)
    {
        try
        {
            return work();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            Fail(operation, exception);
            return fallback();
        }
    }

    /// <summary>建立失敗就不參與，回傳 null。</summary>
    public static T? Create<T>([Localizable(false)] string operation, Func<T?> work)
        where T : class
    {
        return Run<T?>(operation, work, fallback: null);
    }

    /// <summary>
    /// 向平台問一件可有可無的事；失敗只在詳細診斷打開時記一行。
    /// </summary>
    /// <param name="fallback">問不到時的替代值，必須本身就是可用的答案。</param>
    public static T Probe<T>([Localizable(false)] string operation, Func<T> work, T fallback)
    {
        try
        {
            return work();
        }
        catch (OperationCanceledException)
        {
            return fallback;
        }
        catch (Exception exception)
        {
            SqlAssistDiagnostics.Write($"{operation}失敗：{exception.Message}");
            return fallback;
        }
    }

    /// <summary>
    /// 沒有回傳值的探測：呼叫端在呼叫前就已經備妥可用的值，這裡只是試著換成更好的。
    /// </summary>
    public static void Probe([Localizable(false)] string operation, Action work)
    {
        Probe(
            operation,
            () =>
            {
                work();
                return true;
            },
            fallback: false);
    }

    /// <summary>
    /// 起一個沒有人會去接結果的背景工作，並整批追蹤成一則通知。
    /// </summary>
    /// <param name="operation">
    /// <see cref="NotificationCatalog"/> 的常數標題；動詞開頭、不含物件名稱與狀態。
    /// </param>
    /// <param name="kind">哪一個子系統。</param>
    /// <param name="origin">
    /// 誰觸發的。<see cref="NotificationOrigin.User"/> 跨得過降噪門檻，因此只有真的由
    /// 使用者按鍵或命令觸發的才可以標它；打字時反覆觸發的標
    /// <see cref="NotificationOrigin.Typing"/>，預載與快取重整標
    /// <see cref="NotificationOrigin.Ambient"/>。
    /// </param>
    /// <param name="level">詳細度門檻。</param>
    /// <param name="document">
    /// 文件延後工作必須帶原始來源，不能在執行時猜目前取得焦點的文件。
    /// </param>
    /// <param name="subject">這件事作用在哪個物件；沒有單一物件時留空。</param>
    /// <remarks>
    /// 三軸都要明寫。帶預設值的版本讓「忘了分類」與「想過之後選了 Unclassified」
    /// 在程式碼上長得一樣，而漏掉的那一個會用最寬鬆的門檻一路顯示到使用者面前。
    /// </remarks>
    public static void Begin([Localizable(false)] string operation, Func<Task> work,
        NotificationKind kind, NotificationOrigin origin, NotificationLevel level,
        string document, string subject = "")
    {
        Begin(operation, _ => work(), kind, origin, level, document, subject);
    }

    /// <inheritdoc cref="Begin(string, Func{Task}, NotificationKind, NotificationOrigin, NotificationLevel, string, string)"/>
    /// <param name="work">拿得到自己那一則通知；沒有擲例外、但使用者要知道為什麼沒做成時寫在上面。</param>
    public static void Begin([Localizable(false)] string operation, Func<NotificationScope, Task> work,
        NotificationKind kind, NotificationOrigin origin, NotificationLevel level,
        string document, string subject = "")
    {
        _ = AwaitAsync(operation, scope => work(scope!), expected: false, document, kind, origin, level, subject);
    }

    /// <inheritdoc cref="Begin(string, Func{Task}, NotificationKind, NotificationOrigin, NotificationLevel, string, string)"/>
    public static void Begin([Localizable(false)] string operation, Action work,
        NotificationKind kind, NotificationOrigin origin, NotificationLevel level,
        string document, string subject = "")
    {
        Begin(operation, () => Task.Run(work), kind, origin, level, document, subject);
    }

    /// <summary>
    /// 背景做一件可有可無的事——預先載入、預熱連線、重新確認狀態。
    /// </summary>
    /// <remarks>
    /// 這些工作失敗只代表下一次按鍵要自己付一次成本，功能本身沒有壞。
    /// 連線斷掉時它們會連續失敗，所以紀錄層級跟 <see cref="Probe{T}"/> 一樣。
    /// </remarks>
    public static void BeginProbe([Localizable(false)] string operation, Func<Task> work)
    {
        _ = AwaitAsync(operation, _ => work(), expected: true);
    }

    /// <inheritdoc cref="BeginProbe(string, Func{Task})"/>
    public static void BeginProbe([Localizable(false)] string operation, Action work)
    {
        BeginProbe(operation, () => Task.Run(work));
    }

    /// <summary>
    /// 接手一個已經在跑、呼叫端逾時或取消而放掉等待的工作，替它接住之後才出的錯。
    /// </summary>
    /// <remarks>
    /// 不 <c>await</c> 它：等一個不是自己起的工作正是 VSTHRD003 要擋的，而呼叫端包成
    /// <c>() =&gt; running</c> 或這裡直接等都會踩到。這裡只在執行緒集區上掛一個續程接它的錯，
    /// 沒有人等它，也就沒有那條規則防的互鎖。取消是放掉等待那一方造成的，不記。
    /// </remarks>
    public static void BeginProbe([Localizable(false)] string operation, Task running)
    {
        if (running is null) throw new ArgumentNullException(nameof(running));

        _ = running.ContinueWith(
            task => Report(operation, task.Exception!.GetBaseException(), expected: true),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static async Task AwaitAsync([Localizable(false)] string operation, Func<NotificationScope?, Task> work, bool expected, string document = "",
        NotificationKind kind = NotificationKind.Unclassified,
        NotificationOrigin origin = NotificationOrigin.Ambient,
        NotificationLevel level = NotificationLevel.Info,
        string subject = "")
    {
        // 預載由目錄實際查詢計數，避免命中快取與定期探測也冒出提示。
        // BeginProbe 走 expected: true，這裡就是它不整批追蹤的那一行。
        using var notification = expected
            ? null
            : NotificationCenter.Default.Begin(operation, kind, origin, level, subject, document);
        try
        {
            await work(notification).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            notification?.Cancel();
        }
        catch (Exception exception)
        {
            notification?.Fail();
            Report(operation, exception, expected);
        }
    }

    /// <summary>沒有人接的背景工作失敗時記一筆；預期會連續失敗的只在詳細診斷記訊息。</summary>
    private static void Report([Localizable(false)] string operation, Exception exception, bool expected)
    {
        if (expected) SqlAssistDiagnostics.Write($"{operation}失敗：{exception.Message}");
        else SqlAssistDiagnostics.WriteAlways($"{operation}失敗：{exception}");
    }

    /// <summary>不該發生的失敗：完整堆疊寫進紀錄檔，並讓使用者看到一則失敗。</summary>
    /// <remarks>
    /// 只寫紀錄檔的話，使用者看到的只是功能安靜地不作用。節流與防遞迴在
    /// <see cref="UnexpectedFailureNotice"/>：這一族包著按鍵與通知島自己的重畫，壞掉時會連續失敗。
    /// 背景工作的 <see cref="Report"/> 不走這裡：非預期的那一種有自己的通知範圍，已經記成失敗，
    /// 再送一則就是同一件事兩列。
    /// </remarks>
    private static void Fail([Localizable(false)] string operation, Exception exception)
    {
        SqlAssistDiagnostics.WriteAlways($"{operation}失敗：{exception}");
        UnexpectedFailureNotice.Default.Report(operation);
    }
}
