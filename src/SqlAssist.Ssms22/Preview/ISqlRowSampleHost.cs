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
    /// 在背景讀一批資料；沒有可用的連線時為 null。
    /// </summary>
    /// <remarks>失敗一律寫在結果裡，只有取消會丟例外：畫面靠回來的結果離開「讀取中」。</remarks>
    Task<SqlRowSampleResult?> LoadAsync(SqlRowSampleRequest request, CancellationToken cancellationToken);

    /// <summary>把同一個條件寫成查詢，開在新的查詢視窗。</summary>
    /// <returns>成功時為 null，否則是要顯示給使用者的那一句。</returns>
    string? OpenQuery(SqlObjectInfo target, SqlRowCondition condition);
}
