using System;
using System.ComponentModel;
using System.Data;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace SqlAssist.Ssms22.Connections;

/// <summary>
/// 查詢視窗執行使用者 SQL 的那一條連線，此刻的樣子。
/// </summary>
/// <remarks>
/// 其他功能一律開自己的連線（<see cref="SsmsConnectionSource"/>），不碰這一條。例外只有一種：
/// <c>#</c> 開頭的暫存資料表只有建立它的連線看得到。SSMS 公開的服務每次都交回新建的連線，
/// 所以只能反射。拿不到就是這一輪不做。
///
/// 借出去的規則：只在 UI 執行緒上用、用完才放手、不關閉、不換資料庫、不存起來。
/// </remarks>
internal readonly struct SqlWindowSession
{
    [Localizable(false)]
    private const string EditorTypeName =
        "Microsoft.SqlServer.Management.UI.VSIntegration.Editors.ScriptAndResultsEditorControl";

    private SqlWindowSession(IDbConnection? connection, bool isBusy)
    {
        Connection = connection;
        IsBusy = isBusy;
    }

    /// <summary>沒有視窗、沒有連線或同時連著多部伺服器時為 null。</summary>
    public IDbConnection? Connection { get; }

    /// <summary>正在執行查詢；這時候碰那條連線，出錯的會是使用者的查詢。</summary>
    public bool IsBusy { get; }

    /// <summary>找出 <paramref name="moniker"/> 那個查詢視窗；認視窗的規則與 SSMS 自己的服務相同。</summary>
    public static SqlWindowSession Find(string? moniker)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (string.IsNullOrEmpty(moniker) ||
            Package.GetGlobalService(typeof(SVsUIShell)) is not IVsUIShell shell ||
            ErrorHandler.Failed(shell.GetDocumentWindowEnum(out var frames)) || frames is null)
        {
            return default;
        }

        var next = new IVsWindowFrame[1];

        while (frames.Next(1, next, out var fetched) == VSConstants.S_OK && fetched == 1)
        {
            // 上次開著、這次還沒點過的分頁不去叫醒：問它的內容會讓 SSMS 當場載入。
            if (ErrorHandler.Succeeded(next[0].GetProperty((int)__VSFPROPID6.VSFPROPID_PendingInitialization, out var pending)) &&
                pending is true)
            {
                continue;
            }

            if (ErrorHandler.Succeeded(next[0].GetProperty((int)__VSFPROPID.VSFPROPID_DocView, out var view)) &&
                view is not null &&
                SsmsReflection.InheritsFrom(view.GetType(), EditorTypeName) &&
                string.Equals(SsmsReflection.Property(view, "Moniker") as string, moniker, StringComparison.Ordinal))
            {
                return Read(view);
            }
        }

        return default;
    }

    /// <summary>從查詢視窗的控制項讀出連線與執行狀態。</summary>
    private static SqlWindowSession Read(object editor)
    {
        switch (SsmsReflection.Property<bool>(editor, "IsExecuting"))
        {
            case true:
                return new SqlWindowSession(null, isBusy: true);

            // 讀不出是不是在執行（SSMS 改版）就不借：猜錯的代價是使用者的查詢失敗。
            case null:
                return default;
        }

        // 多伺服器查詢的連線把每一句送到每一台，它沒有「這一條連線上的」暫存資料表。
        return SsmsReflection.Field(editor, "m_connection") is IDbConnection { State: ConnectionState.Open } connection &&
               connection.GetType().Name == "SqlConnection"
            ? new SqlWindowSession(connection, isBusy: false)
            : default;
    }
}
