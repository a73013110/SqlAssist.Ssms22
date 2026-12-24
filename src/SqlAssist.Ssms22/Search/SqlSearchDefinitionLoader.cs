using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using SqlAssist.Core.Notifications;
using SqlAssist.Metadata.Caching;
using SqlAssist.Metadata.Formatting;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Search;
using SqlAssist.Ssms22.Settings;

namespace SqlAssist.Ssms22.Search;

/// <summary>
/// 為預覽面板按需取回一個物件的完整定義。
/// </summary>
/// <remarks>
/// 與 <see cref="SqlSearchActivation"/> 同一條路徑、同一組出處：
/// <c>SqlMetadataCatalog.GetStructureAsync</c> 取第三／四層，
/// <see cref="SqlObjectScript"/> 組指令碼（排版仍只有 <see cref="TSqlScriptRenderer"/> 一份）。
/// 差別只在選項——這裡是唯讀的閱讀表面，用預覽那一組；F12 那一條要拿去執行，多蓋三項。
///
/// <b>禁止</b>持有 <c>ISqlConnectionSource</c>：所有權在 <c>SqlMetadataCatalogRegistry</c>，
/// 目錄一律向 <see cref="SqlSearchCatalogs"/> 要——清單搜哪一台，這裡就讀哪一台。
/// 自己去問作用中查詢視窗的症狀是：使用者指名了別台伺服器，清單來自那一台，
/// 預覽卻畫著查詢視窗那台同號的物件，而兩份看起來都很正常。
/// 查不到就說查不到，<b>禁止</b>退回拿目前連線裡同名的物件回答。
///
/// 自己<b>不留</b>指令碼：重選不重查由目錄的快取負責，重排一次在背景只是幾毫秒。再記一份的話，
/// 有效期、重新整理與指令碼設定都要各自再作廢它一次，漏掉的那一種就是畫著舊的定義。
/// </remarks>
internal sealed class SqlSearchDefinitionLoader
{
    private readonly SqlSearchCatalogs _catalogs;

    /// <summary>使用者按下重新整理的那一刻；沒按過時就是照快取。只在 UI 執行緒上讀寫。</summary>
    private SqlMetadataFreshness _freshness = SqlMetadataFreshness.Cached;

    internal SqlSearchDefinitionLoader(SqlSearchCatalogs catalogs) =>
        _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));

    /// <summary>在這之前讀過的定義都不算數。</summary>
    internal void Refresh() => _freshness = SqlMetadataFreshness.Current;

    /// <summary>
    /// 取回這一筆指向的那個物件的完整定義。
    /// </summary>
    /// <remarks>
    /// 在 UI 執行緒上呼叫，也在 UI 執行緒上回來；查詢與組指令碼一律在背景。
    /// <b>禁止</b>在 UI 執行緒同步等待——第四層是五次查詢，而使用者只是按了一下方向鍵。
    /// </remarks>
    internal async Task<SqlSearchDefinitionText> LoadAsync(
        SqlCatalogSearchTarget target, CancellationToken cancellationToken)
    {
        if (target is null) throw new ArgumentNullException(nameof(target));

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

        var objectInfo = new SqlObjectInfo(
            target.ObjectId, target.SchemaName, target.Name, target.Kind, target.DatabaseName);

        // 這一筆在哪一台，這裡就讀哪一台；範圍已經換到別台時照實說，不拿那一台同號的物件代答。
        // 換資料庫的規則與查詢視窗那條路徑共用同一份。
        var resolved = _catalogs.ResolveFor(objectInfo, target.Origin, out var elsewhere);

        if (elsewhere) return new SqlSearchDefinitionText("", SqlSearchCatalogs.ElsewhereNotice(target.Origin));

        if (resolved is not { } catalog)
        {
            return new SqlSearchDefinitionText("", _catalogs.Selection.ServerName is { } server
                ? SqlSearchText.ServerUnreachable(server)
                : SqlSearchText.NoServerForDefinition);
        }

        var freshness = _freshness;
        SqlObjectStructure? structure;

        try
        {
            // Task.Run 而不是直接 await：GetStructureAsync 在第一個 await 之前是同步跑的，
            // 留在 UI 執行緒上就是第四層查詢的準備工作卡住畫面。
            structure = await Task
                .Run(
                    () => catalog.GetStructureAsync(
                        objectInfo, freshness, cancellationToken, NotificationOrigin.Typing),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DbException error)
        {
            // 中繼資料那一層已經把查詢失敗降級成 null，這一道接的是降級接不到的那幾種
            // （連線在途中被關掉）。冒出去的話，平台邊界每選一列就記一份完整堆疊。
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(CancellationToken.None);
            return new SqlSearchDefinitionText(
                "", SqlSearchText.DefinitionFailed(objectInfo.QualifiedName, error.Message));
        }

        if (structure is null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(CancellationToken.None);
            return new SqlSearchDefinitionText(
                "",
                SqlSearchText.DefinitionMissing(target.DatabaseName, objectInfo.QualifiedName));
        }

        // 種類與這一次的資料齊不齊由 SqlObjectScript 那一支問；任一道不過它就整段換成註解，
        // 這裡不再自己判斷，也不自己組任何一段 T-SQL。
        var script = await Task
            .Run(
                () => SqlObjectScript
                    .BuildEditable(structure, SqlScriptPreferences.Create(Environment.NewLine, structure.Object))
                    .Text,
                cancellationToken)
            .ConfigureAwait(false);

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        return new SqlSearchDefinitionText(script, null);
    }
}
