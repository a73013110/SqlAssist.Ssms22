using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;
using SqlAssist.Metadata.Querying;

namespace SqlAssist.Metadata.Sampling;

/// <summary>資料讀不回來的原因；每一種要使用者做的事不同。</summary>
public enum SqlRowSampleFailureKind
{
    /// <summary>其他錯誤，伺服器的訊息就是線索；條件打錯欄名也在這裡。</summary>
    Server,

    /// <summary>沒有讀取權限。</summary>
    Denied,

    /// <summary>超過時間，自己停下來的。</summary>
    Timeout,

    /// <summary>沒有送出去：使用者寫的運算式現在跑，可能害到他的交易。</summary>
    ExpressionRefused,

    /// <summary>查詢視窗的連線現在讀不到；訊息已經說明原因，排除之後可以再試。</summary>
    Unavailable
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

    /// <summary>為什麼沒有：伺服器說的那句話，或這裡自己的說明；成功時為空字串。</summary>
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

    /// <summary>
    /// 借查詢視窗的連線讀時，整輪的上限。
    /// </summary>
    /// <remarks>那時在 UI 執行緒上等，使用者整個 SSMS 都動不了；見 <see cref="LoadFromSession"/>。</remarks>
    public const int SessionTimeoutSeconds = 2;

    public const int SessionSearchWholeTimeoutSeconds = 5;

    private const string NewLine = "\r\n";

    /// <remarks>開自己的連線讀，可以在背景跑、隨時取消。</remarks>
    public static SqlRowSampleResult Load(
        ISqlConnectionSource connectionSource, SqlRowSampleRequest request, CancellationToken cancellationToken = default)
    {
        if (connectionSource is null) throw new ArgumentNullException(nameof(connectionSource));
        if (request is null) throw new ArgumentNullException(nameof(request));

        return SqlQuerySession.TryRun(
                   connectionSource,
                   "讀取資料樣本",
                   request.Source.Object.QualifiedName,
                   request.TimeoutSeconds,
                   cancellationToken,
                   session => SqlRowSampleResult.Loaded(Load(session, request, ReadSize(session, request.Source))),
                   out var failure) ??
               SqlRowSampleResult.Failed(KindOf(failure), failure?.Message ?? "");
    }

    /// <summary>
    /// 借查詢視窗自己的連線讀暫存資料表。
    /// </summary>
    /// <remarks>
    /// 欄位每次重問：同一個名稱常常卸除再建成另一個樣子，而 <c>SELECT … INTO</c> 寫在指令碼裡的本來就
    /// 沒有型別。結果的 <see cref="SqlRowSampleRequest.Source"/> 因此是剛讀到的這一份，不是傳進來的那一份。
    ///
    /// 使用者有交易時照樣可以看，但不執行他寫的運算式（<see cref="SqlRowSampleRequest.RunsUserExpressions"/>）：
    /// 看一眼資料不值得賠上還沒提交的變更。
    /// </remarks>
    /// <param name="connection">要開著、閒著，而且伺服器錯誤會丟例外；用完原樣還回去。</param>
    public static SqlRowSampleResult LoadFromSession(IDbConnection connection, SqlRowSampleRequest request)
    {
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (request is null) throw new ArgumentNullException(nameof(request));

        var target = request.Source.Object;

        return SqlQuerySession.TryRunOn(
                   connection,
                   "讀取暫存資料表樣本",
                   target.QualifiedName,
                   request.TimeoutSeconds,
                   CancellationToken.None,
                   session =>
                   {
                       if (SqlSessionTable.Read(session, target) is not { } table)
                       {
                           return SqlRowSampleResult.Failed(SqlRowSampleFailureKind.Unavailable, RowSampleText.NotExecuting);
                       }

                       if (table.Structure is not { } structure)
                       {
                           return SqlRowSampleResult.Failed(SqlRowSampleFailureKind.Unavailable, RowSampleText.TableNotFound(target.Name));
                       }

                       var current = request.WithSource(new SqlRowSampleSource(structure));

                       return table.HasOpenTransaction && current.RunsUserExpressions
                           ? SqlRowSampleResult.Failed(SqlRowSampleFailureKind.ExpressionRefused, RowSampleText.OpenTransaction)
                           : SqlRowSampleResult.Loaded(Load(session, current, table.Size));
                   },
                   out var failure) ??
               SqlRowSampleResult.Failed(KindOf(failure), failure?.Message ?? "");
    }

    private static SqlRowSample Load(SqlQuerySession session, SqlRowSampleRequest request, SqlRowSampleSize? size)
    {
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

    private static SqlRowSampleSize? ReadSize(SqlQuerySession session, SqlRowSampleSource source) =>
        source.HasRowPages
            ? session.ReadList(
                SqlRowSampleQueries.Size, SqlRowSampleSize.Read, SqlRowSampleQueries.ObjectId(source.Object.ObjectId)).FirstOrDefault()
            : null;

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
