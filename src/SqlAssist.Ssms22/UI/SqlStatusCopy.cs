using System;
using System.Threading.Tasks;
using System.Windows;
using SqlAssist.Core.Localization;

namespace SqlAssist.Ssms22.UI;

/// <summary>
/// 按下「複製」並在同一個視窗的狀態列說結果；沒有通知可看的對話框與浮動預覽用這一支。
/// </summary>
/// <remarks>
/// 剪貼簿被鎖住由 <see cref="SqlClipboard"/> 重試並回報。其餘例外（多半是產生內容時）也在這裡接住：
/// 複製不成功不值得關掉視窗，但使用者一定要看得到，否則會以為下一次貼上是新的內容。
/// </remarks>
internal static class SqlStatusCopy
{
    public static void Text(Func<string> text, string copied, Action<string> report) =>
        Run(() => (new DataObject(DataFormats.UnicodeText, text()), copied), report);

    /// <param name="build">產生內容與成功時的那一句；丟出的例外當作複製失敗回報。</param>
    public static void Run(Func<(IDataObject Data, string Copied)> build, Action<string> report) => _ = RunAsync(build, report);

    private static async Task RunAsync(Func<(IDataObject Data, string Copied)> build, Action<string> report)
    {
        try
        {
            var (data, copied) = build();
            report(await SqlClipboard.WriteAsync(data).ConfigureAwait(true) ?? copied);
        }
        catch (Exception exception)
        {
            SqlAssistDiagnostics.WriteAlways("複製失敗：" + exception.Message);
            report(CommonText.CopyFailed(exception.Message));
        }
    }
}
