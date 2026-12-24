using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using SqlAssist.Metadata.Querying;

namespace SqlAssist.Metadata.Sampling;

/// <summary>資料讀不回來的原因；三種要使用者做的事不同。</summary>
public enum SqlRowSampleFailureKind
{
    /// <summary>其他錯誤，伺服器的訊息就是線索；條件打錯欄名也在這裡。</summary>
    Server,

    /// <summary>沒有讀取權限。</summary>
    Denied,

    /// <summary>超過時間，自己停下來的。</summary>
    Timeout
}

/// <summary>讀一批資料的結果：拿到，或說得出為什麼沒有。</summary>
public sealed class SqlRowSampleResult
{
    private SqlRowSampleResult(SqlRowSample? sample, SqlRowSampleFailureKind failure, string message)
    {
        Sample = sample;
        Failure = failure;
        Message = message;
    }

    /// <summary>讀不到時為 null，原因見 <see cref="Failure"/>。</summary>
    public SqlRowSample? Sample { get; }

    public SqlRowSampleFailureKind Failure { get; }

    /// <summary>伺服器說的那句話；成功時為空字串。</summary>
    public string Message { get; }

    public static SqlRowSampleResult Loaded(SqlRowSample sample) =>
        new(sample ?? throw new ArgumentNullException(nameof(sample)), default, "");

    public static SqlRowSampleResult Failed(SqlRowSampleFailureKind kind, string message) => new(null, kind, message);
}

/// <summary>讀一批看得出資料長相的資料列，並且不拖累那台伺服器。</summary>
public static class SqlRowSampleLoader
{
    /// <summary>超過就停：只是想看一眼，不值得讓別人等。</summary>
    public const int TimeoutSeconds = 5;

    /// <summary>使用者明白要求整張表找時，多給的時間。</summary>
    public const int SearchWholeTimeoutSeconds = 30;

    private const string NewLine = "\r\n";

    public static SqlRowSampleResult Load(
        ISqlConnectionSource connectionSource, SqlRowSampleRequest request, CancellationToken cancellationToken = default)
    {
        if (connectionSource is null) throw new ArgumentNullException(nameof(connectionSource));
        if (request is null) throw new ArgumentNullException(nameof(request));

        var sample = SqlQuerySession.TryRun(
            connectionSource,
            "讀取資料樣本",
            request.Source.Object.QualifiedName,
            request.SearchWhole ? SearchWholeTimeoutSeconds : TimeoutSeconds,
            cancellationToken,
            session => Load(session, request),
            out var failure);

        return sample is not null
            ? SqlRowSampleResult.Loaded(sample)
            : SqlRowSampleResult.Failed(KindOf(failure), failure?.Message ?? "");
    }

    private static SqlRowSample Load(SqlQuerySession session, SqlRowSampleRequest request)
    {
        var size = request.Source.HasRowPages ? ReadSize(session, request.Source.Object.ObjectId) : null;
        var plan = SqlRowSamplePlan.Create(request.Source, request.Condition, request.SearchWhole, size);
        var rows = ReadRows(session, request, plan);

        // 大量刪除後留下一堆空頁的資料表，抽到的可能全是空頁；說成「沒有資料」是錯的。
        if (rows.Count == 0 && request.Condition.IsEmpty && plan.Scope == SqlRowSampleScope.Random)
        {
            plan = SqlRowSamplePlan.First;
            rows = ReadRows(session, request, plan);
        }

        return new SqlRowSample(request, plan.Scope, size?.Rows, rows);
    }

    private static SqlRowSampleSize? ReadSize(SqlQuerySession session, int objectId)
    {
        SqlRowSampleSize? size = null;

        session.ForEach(
            SqlRowSampleQueries.Size,
            record =>
            {
                if (!record.IsDBNull(0) && !record.IsDBNull(1))
                {
                    size = new SqlRowSampleSize(record.GetInt64(0), record.GetInt64(1));
                }
            },
            SqlRowSampleQueries.ObjectId(objectId));

        return size;
    }

    private static List<object?[]> ReadRows(SqlQuerySession session, SqlRowSampleRequest request, SqlRowSamplePlan plan) =>
        session.ReadList(
            SqlRowSampleQueries.Rows(request.Source, request.Condition, plan, NewLine),
            record =>
            {
                var values = new object?[record.FieldCount];
                record.GetValues(values!);
                return values;
            });

    private static SqlRowSampleFailureKind KindOf(DbException? failure) =>
        SqlServerErrorCodes.IsTimeout(failure) ? SqlRowSampleFailureKind.Timeout
        : SqlServerErrorCodes.IsDenied(failure) ? SqlRowSampleFailureKind.Denied
        : SqlRowSampleFailureKind.Server;
}
