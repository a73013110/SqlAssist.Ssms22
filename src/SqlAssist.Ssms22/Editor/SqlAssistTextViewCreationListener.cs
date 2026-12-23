using System;
using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using SqlAssist.Core.Completion;
using SqlAssist.Ssms22.Completion;
using SqlAssist.Ssms22.Preview;
using SqlAssist.Ssms22.SqlMemory;
using SqlAssist.Ssms22.Settings;
using SqlAssist.Ssms22.Signatures;
using SqlAssist.Ssms22.Snippets;
using SqlAssist.Ssms22.Wildcards;

namespace SqlAssist.Ssms22.Editor;

[Export(typeof(IWpfTextViewCreationListener))]
[Name("SqlAssist SSMS 22 View Setup")]
[ContentType("SQL")]
[TextViewRole(PredefinedTextViewRoles.Editable)]
internal sealed class SqlAssistTextViewCreationListener : IWpfTextViewCreationListener
{
    [Import(typeof(SVsServiceProvider))]
    internal IServiceProvider ServiceProvider { get; set; } = null!;

    /// <summary>
    /// 新版非同步 IntelliSense 的 broker，結構預覽要靠它得知清單開了沒。
    /// </summary>
    /// <remarks>
    /// 允許缺席：SSMS 若沒有匯出這個實作，整個 MEF part 不可以因此組合失敗，
    /// 否則連建議清單都會跟著失效。
    /// </remarks>
    [Import(AllowDefault = true)]
    internal IAsyncCompletionBroker? AsyncCompletionBroker { get; set; }

    /// <summary>原生 Snippet Expansion 的舊版文字緩衝區橋接；缺席時退回游標模式。</summary>
    [Import(AllowDefault = true)]
    internal IVsEditorAdaptersFactoryService? EditorAdapters { get; set; }

    /// <summary>
    /// 結構預覽需要的編輯器服務。
    /// </summary>
    /// <remarks>
    /// 預覽由按鍵處理與提示連結建立，那些呼叫端拿不到 MEF 容器，
    /// 所以在這裡登記成靜態實例。
    ///
    /// 允許缺席：這個元件一旦組合失敗，整個接聽器都不會執行，
    /// 連建議清單都會跟著失效——為了一個預覽視窗付這個代價不值得。
    /// </remarks>
    [Import(AllowDefault = true)]
    internal SqlPreviewServices? PreviewServices { get; set; }

    /// <summary>
    /// 「按 Tab 展開所有欄位」那個提示用的視窗工廠，與滑鼠停留提示同一套。
    /// </summary>
    /// <remarks>
    /// 允許缺席：拿不到就只是沒有提示，展開本身照常可用。
    /// </remarks>
    [Import(AllowDefault = true)]
    internal IToolTipPresenterFactory? ToolTipPresenterFactory { get; set; }

    /// <summary>
    /// 純量函式的簽章提示走平台的 broker；參數提示續接要請它回來時用得到。
    /// </summary>
    /// <remarks>
    /// 允許缺席：拿不到就只剩 SSMS 那一份參數資訊能請，續接本身照常。
    /// </remarks>
    [Import(AllowDefault = true)]
    internal ISignatureHelpBroker? SignatureHelpBroker { get; set; }

    /// <remarks>
    /// 這個方法由編輯器建立流程直接呼叫，丟出例外會讓整個 SQL 編輯器開不起來，
    /// 因此一律收斂：擴充功能失效總比查詢視窗打不開好。
    /// </remarks>
    public void TextViewCreated(IWpfTextView textView)
    {
        SqlAssistPlatformGuard.Run("建立 SQL 編輯器時初始化 SqlAssist", () =>
        {
            // 先掛上關閉事件再計數：反過來的話，中間任何一次失敗都會讓計數只增不減，
            // 而「關於與診斷」的編輯器數量就會永遠停在一個對不上的值。
            textView.Closed += OnTextViewClosed;
            SqlAssistRuntimeState.MarkTextViewCreated();
            ActiveSqlEditor.Track(textView); // 工具選單的命令需要知道游標在哪個編輯器。

            // 套件可能還沒載入（自動載入與第一個查詢視窗的先後順序不保證），
            // 所以設定與視窗狀態在這裡也接一次；兩者都是重複呼叫無害。
            SqlAssistSettingsStore.Initialize(ServiceProvider);
            PreviewWindowState.Initialize(ServiceProvider);

            // 結構預覽要跟著建議清單開關，也要在清單開起來的空檔先把視窗建好。
            if (PreviewServices is { } previewServices)
            {
                SqlPreviewServices.Register(previewServices);
                SqlPreviewSessionHook.Attach(textView, AsyncCompletionBroker, ServiceProvider);
            }

            SqlWildcardHint.Attach(textView, AsyncCompletionBroker, ToolTipPresenterFactory);
            SqlParameterHintKeeper.Attach(textView, ServiceProvider, SignatureHelpBroker);

            // SQL Memory 的來源。一律接上，實際擷不擷取由設定當場回答——設定在編輯器
            // 開起來之後才打開時，沒有接線的那些視窗會整個工作階段都記不到東西。
            SqlCaptureTracker.Attach(textView, ServiceProvider);

            // 殼層命令要在別人之前攔到，掛得越早越好；同時它也是「按了某個鍵卻沒
            // 反應」時唯一看得到命令的地方，所以放在其他接線之前。
            SqlShellCommandFilter.Attach(textView, EditorAdapters, ServiceProvider);

            if (EditorAdapters is { } adapters)
            {
                SqlSnippetExpansionController.Attach(textView, adapters, AsyncCompletionBroker);
            }

            // 趁編輯器剛開、SSMS 還不忙的時候先建好內建目錄並解析連線，否則第一次按鍵要付這筆成本。
            SqlAssistPlatformGuard.BeginProbe("預先初始化建議清單", () => SqlCompletionWarmup.RunAsync());
            SqlCompletionServices.GetMetadataService(textView, ServiceProvider).BeginWarmup();
            SqlAssistDiagnostics.WriteAlways("SQL 編輯器已建立，SqlAssist 已載入", textView);
        });
    }

    private static void OnTextViewClosed(object sender, EventArgs eventArgs)
    {
        if (sender is IWpfTextView textView)
        {
            textView.Closed -= OnTextViewClosed;
        }

        SqlAssistRuntimeState.MarkTextViewClosed();
    }
}
