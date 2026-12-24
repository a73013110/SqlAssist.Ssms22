using System.ComponentModel;
using System.Linq;
using System.Threading;
using SqlAssist.Metadata.Caching;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Querying;

namespace SqlAssist.Metadata.Sampling;

/// <summary>一條連線上的暫存資料表，此刻實際的樣子。</summary>
internal sealed class SqlSessionTable
{
    /// <summary>
    /// 暫存資料表的目錄都在 <c>tempdb</c>，連線卻停在使用者的資料庫上。
    /// </summary>
    [Localizable(false)]
    private static readonly SqlCatalogQualifier TempDb = SqlCatalogQualifier.ForDatabase("tempdb");

    private SqlSessionTable(SqlObjectStructure? structure, bool hasOpenTransaction, SqlRowSampleSize? size)
    {
        Structure = structure;
        HasOpenTransaction = hasOpenTransaction;
        Size = size;
    }

    /// <summary>這條連線上沒有這張表時為 null。</summary>
    public SqlObjectStructure? Structure { get; }

    public bool HasOpenTransaction { get; }

    public SqlRowSampleSize? Size { get; }

    /// <summary>
    /// 一趟往返問完欄位、索引與大小；這條連線沒有真的執行時為 null。
    /// </summary>
    /// <remarks>與資料庫裡的資料表同一份查詢與讀取器，只是目錄指到 <c>tempdb</c>。</remarks>
    public static SqlSessionTable? Read(SqlQuerySession session, SqlObjectInfo target)
    {
        var batch = new SqlMetadataBatch();
        var columns = batch.Add(SqlMetadataQueries.Columns, SqlMetadataReader.ReadColumn);
        var indexes = batch.Add(SqlMetadataQueries.Indexes, SqlMetadataReader.ReadIndexRow);
        var size = batch.Add(SqlRowSampleQueries.Size, SqlRowSampleSize.Read);

        return session.Read(
            SqlRowSampleQueries.SessionTable + "\n" + batch.Compose(query => TempDb.Compose(query)),
            (reader, _) =>
            {
                if (!reader.Read()) return null;

                var hasOpenTransaction = reader.GetInt32(1) > 0;
                if (reader.IsDBNull(0)) return new SqlSessionTable(null, hasOpenTransaction, null);

                reader.NextResult();
                batch.Read(reader, CancellationToken.None);

                return new SqlSessionTable(
                    new SqlObjectStructure(new SqlObjectDetail(target, columns), SqlIndexInfo.FromRows(indexes)),
                    hasOpenTransaction,
                    size.FirstOrDefault());
            },
            SqlRowSampleQueries.SessionTableName(target.Name));
    }
}
