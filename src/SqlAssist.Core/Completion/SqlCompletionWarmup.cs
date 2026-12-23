using System.Threading;
using System.Threading.Tasks;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Settings;
using SqlAssist.Core.Snippets;

namespace SqlAssist.Core.Completion;

/// <summary>趁編輯器剛開好，在背景把第一份建議清單要付的一次性成本先付掉。</summary>
/// <remarks>
/// 內建目錄要建索引，整條路徑的程式碼第一次執行還要 JIT 編譯，合起來兩百毫秒左右；
/// 沒有人先跑過的話，全落在第一次按鍵的 UI 執行緒上，之後每一次不到一毫秒。
/// 走真的那條路徑而不是逐一點名要初始化的類別：以後多了目錄或多了一步，這裡不必跟著改。
/// </remarks>
public static class SqlCompletionWarmup
{
    // 選取清單、資料來源與條件各走過一次：三種位置問的目錄不同。
    private static readonly string[] Scripts =
    {
        "SEL",
        "SELECT l. FROM dbo.Loan AS l WHERE l.LoanNo = 1 AND ",
        "SELECT LoanNo FROM "
    };

    private static int _started;

    /// <summary>整個程序只跑一次，之後的呼叫立刻完成；在執行緒集區上跑，不查資料庫。</summary>
    /// <remarks>
    /// 離開呼叫端的執行緒由這裡負責：沒有資料庫的路徑每一步都當場完成，
    /// 交給呼叫端 await 的話整段會在它的執行緒上同步跑完，而呼叫端正是 UI 執行緒。
    /// </remarks>
    public static Task RunAsync(CancellationToken cancellationToken = default) =>
        Interlocked.Exchange(ref _started, 1) == 0
            ? Task.Run(() => WalkAsync(cancellationToken), cancellationToken)
            : Task.CompletedTask;

    private static async Task WalkAsync(CancellationToken cancellationToken)
    {
        var settings = new SqlAssistSettings();
        var builtIn = BuiltInSuggestionCatalog.Create(SqlSnippetLibrary.Empty);

        foreach (var script in Scripts)
        {
            var context = SqlCompletionContextAnalyzer.Analyze(script);
            var candidates = await SqlCompletionCandidates
                .GetAsync(context, builtIn, settings, SqlCompletionMetadata.None, cancellationToken)
                .ConfigureAwait(false);

            var sorted = SuggestionList.Sort(candidates, suggestion => suggestion);
            SuggestionList.Update(
                sorted, suggestion => suggestion.DisplayText, suggestion => suggestion, "l", SuggestionCategorySet.Empty, cancellationToken);
        }

        SqlBuiltInDocCatalog.TryGet("SELECT", SqlBuiltInKind.Statement, out _);
    }
}
