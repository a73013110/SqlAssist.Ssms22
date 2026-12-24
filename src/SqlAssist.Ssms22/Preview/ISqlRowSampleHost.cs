using System.Threading;
using System.Threading.Tasks;
using SqlAssist.Core.Sampling;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Sampling;

namespace SqlAssist.Ssms22.Preview;

/// <summary>「資料」分頁向外要的兩件事：連線在哪裡、查詢視窗怎麼開，都由宿主知道。</summary>
internal interface ISqlRowSampleHost
{
    /// <summary>
    /// 讀一批資料；沒有可用的連線時為 null。
    /// </summary>
    /// <remarks>
    /// 平常在背景讀。暫存資料表（<see cref="SqlRowSampleSource.IsSessionBound"/>）只有查詢視窗自己的
    /// 連線看得到，那一種在 UI 執行緒上讀，時限很短也取消不了。
    /// 回來的來源可能不是送出的那一份：暫存資料表的欄位讀的時候才知道。
    /// 失敗一律寫在結果裡，只有取消會丟例外：畫面靠回來的結果離開「讀取中」。
    /// </remarks>
    Task<SqlRowSampleResult?> LoadAsync(SqlRowSampleRequest request, CancellationToken cancellationToken);

    /// <summary>把同一個條件寫成查詢，開在新的查詢視窗。</summary>
    /// <returns>成功時為 null，否則是要顯示給使用者的那一句。</returns>
    string? OpenQuery(SqlObjectInfo target, SqlRowCondition condition);
}
