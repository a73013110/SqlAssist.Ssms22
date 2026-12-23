using System;

namespace SqlAssist.Metadata.Model;

/// <summary>時態資料表的歷程記錄資料表與保留期間。</summary>
public sealed class SqlSystemVersioning
{
    public SqlSystemVersioning(
        string historySchemaName,
        string historyTableName,
        int? retentionPeriod = null,
        string? retentionUnit = null)
    {
        HistorySchemaName = historySchemaName ?? throw new ArgumentNullException(nameof(historySchemaName));
        HistoryTableName = historyTableName ?? throw new ArgumentNullException(nameof(historyTableName));

        // 無限期在目錄檢視上是 -1，而那就是預設值。
        RetentionPeriod = retentionPeriod > 0 ? retentionPeriod : null;
        RetentionUnit = RetentionPeriod is null ? null : retentionUnit;
    }

    public string HistorySchemaName { get; }

    public string HistoryTableName { get; }

    /// <summary>保留期間；無限期為 null。</summary>
    public int? RetentionPeriod { get; }

    /// <summary><c>DAY</c>、<c>WEEK</c>、<c>MONTH</c> 或 <c>YEAR</c>。</summary>
    public string? RetentionUnit { get; }
}
