using System.Globalization;
using System.Linq;
using System.Text;
using SqlAssist.Core.Parsing;
using SqlAssist.Core.Sampling;
using SqlAssist.Metadata.Querying;

namespace SqlAssist.Metadata.Sampling;

/// <summary>取樣用到的查詢：先問多大，再讀資料；暫存資料表先問它現在長什麼樣子。</summary>
internal static class SqlRowSampleQueries
{
    /// <summary>
    /// 估計列數與頁數，只看目錄檢視。
    /// </summary>
    /// <remarks>
    /// 叢集資料行存放區（<c>type = 5</c>）的資料整份放在大型物件的配置單位裡，只算 <c>IN_ROW_DATA</c>
    /// 會得到零頁；一般資料表反過來，另外存放的長文字不在抽頁的範圍內，算進去會抽得太少。
    /// </remarks>
    internal const string Size = @"SELECT
    (SELECT SUM(p.rows)
     FROM sys.partitions AS p
     WHERE p.object_id = @objectId AND p.index_id IN (0, 1)) AS row_count,
    (SELECT SUM(CASE WHEN i.type = 5 OR a.type = 1 THEN a.used_pages ELSE 0 END)
     FROM sys.indexes AS i
     INNER JOIN sys.partitions AS p ON p.object_id = i.object_id AND p.index_id = i.index_id
     INNER JOIN sys.allocation_units AS a ON a.container_id IN (p.hobt_id, p.partition_id)
     WHERE i.object_id = @objectId AND i.index_id IN (0, 1)) AS page_count;";

    /// <summary>
    /// 認出暫存資料表：編號，以及連線上還有幾層交易。
    /// </summary>
    /// <remarks>
    /// 編號宣告成變數，後面幾條目錄查詢接在同一批裡用，一趟往返就問完。一列都沒有代表這條連線
    /// 根本沒有執行（<c>NOEXEC</c>、<c>SHOWPLAN</c>、<c>FMTONLY</c>），不是資料表不存在。
    /// </remarks>
    internal const string SessionTable = @"DECLARE @objectId int = OBJECT_ID(@name, N'U');
SELECT @objectId AS object_id, @@TRANCOUNT AS open_transactions;";

    /// <summary><see cref="SessionTable"/> 的參數；括號與單引號都跟著值走，不進本文。</summary>
    internal static SqlQueryParameter SessionTableName(string name) =>
        new("@name", System.Data.DbType.String, "tempdb.." + SqlIdentifier.Quote(name));

    /// <summary>
    /// 讀的人不等寫的人，也不讓寫的人等。
    /// </summary>
    /// <remarks>
    /// 寫成連線的隔離層級而不是每張表的 <c>NOLOCK</c>：檢視底下可能是連結伺服器或記憶體最佳化的資料表，
    /// 那幾種遇到提示整句就失敗，而設在連線上每一種都收。
    /// </remarks>
    private const string ReadUncommitted = "SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;";

    internal static SqlQueryParameter ObjectId(int objectId) =>
        new(SqlMetadataQueries.ObjectIdParameterName, System.Data.DbType.Int32, objectId);

    /// <summary>
    /// 讀資料的那一條。
    /// </summary>
    /// <remarks>
    /// 不取別名：條件裡的子查詢才能用資料表自己的名稱指回外層。名稱不帶資料庫，連線已經在那個資料庫上。
    ///
    /// 不用 <c>ORDER BY NEWID()</c>：那要先把每一列的每一欄放進排序，一張寬表光是記憶體授與就超過 1 GB。
    /// 逐列擲一次骰子不必留住任何東西，拿滿就停。<c>NEWID()</c> 一定要和欄位一起放進 <c>CHECKSUM</c>，
    /// 單獨用時整條查詢只算一次，結果是全有或全無。
    /// </remarks>
    internal static string Rows(SqlRowSampleSource source, SqlRowCondition condition, SqlRowSamplePlan plan, string newLine)
    {
        var builder = new StringBuilder(ReadUncommitted).Append(newLine).Append("SELECT TOP (")
            .Append(SqlRowSamplePlan.RowLimit.ToString(CultureInfo.InvariantCulture)).Append(')').Append(newLine);

        for (var index = 0; index < source.Columns.Count; index++)
        {
            builder.Append("    ").Append(source.Columns[index].Projection)
                .Append(index == source.Columns.Count - 1 ? "" : ",").Append(newLine);
        }

        // 暫存資料表沒有結構描述，前綴是空的。
        builder.Append("FROM ").Append(source.Object.SchemaPrefix).Append(SqlIdentifier.Quote(source.Object.Name));

        if (plan.Percent is { } percent)
        {
            builder.Append(" TABLESAMPLE SYSTEM (")
                .Append(percent.ToString("0.##########", CultureInfo.InvariantCulture)).Append(" PERCENT)");
        }

        builder.Append(newLine);

        if (!condition.IsEmpty)
        {
            builder.Append("WHERE ").Append(condition.ToPredicate(newLine)).Append(newLine);
        }
        else if (plan.KeepOutOf is { } keepOutOf && Seed(source) is { } seed)
        {
            builder.Append("WHERE ABS(CONVERT(bigint, CHECKSUM(NEWID(), ").Append(seed).Append("))) % ")
                .Append(keepOutOf.ToString(CultureInfo.InvariantCulture)).Append(" < ")
                .Append(SqlRowSamplePlan.KeepCount.ToString(CultureInfo.InvariantCulture)).Append(newLine);
        }

        // 看一眼資料不值得動用好幾顆處理器；也讓 TOP 一拿滿就能停。
        return builder.Append("OPTION (MAXDOP 1);").ToString();
    }

    private static string? Seed(SqlRowSampleSource source)
    {
        var column = source.Columns.FirstOrDefault(item => item.CanSeedRandom && item.Column.IsPrimaryKey) ??
                     source.Columns.FirstOrDefault(item => item.CanSeedRandom);

        return column is null ? null : SqlIdentifier.Quote(column.Name);
    }
}
