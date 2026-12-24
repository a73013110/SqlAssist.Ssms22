using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Threading;
using SqlAssist.Metadata.Caching;

namespace SqlAssist.Metadata.Querying;

/// <summary>
/// 一條連線上的一輪查詢：逾時、參數、取消與「資料庫說不行」的降級只寫在這裡。
/// </summary>
/// <remarks>
/// 每個載入器各寫一次的話，漏掉哪一項都不會編譯失敗：漏逾時是連線掛住，漏取消是使用者換了
/// 資料庫還在讀舊的，漏分辨取消則是把「使用者按了停止」記成一筆伺服器錯誤。
///
/// 值一律走 <see cref="SqlQueryParameter"/>；識別字不能參數化，要用
/// <c>SqlIdentifier.Quote</c>。這裡沒有「把值拼進本文」的入口。
///
/// <see cref="SqlMetadataCatalog"/> 不走這一份：它在打字路徑上，自己有通知與快取的降級規則，
/// 只共用 <see cref="AddParameter"/>。
/// </remarks>
internal sealed class SqlQuerySession
{
    /// <summary>
    /// 借用別人的連線時，每一條命令前面都要有的設定。
    /// </summary>
    /// <remarks>
    /// 命令一定帶參數，所以驅動程式走 <c>sp_executesql</c>，而它裡面的 <c>SET</c> 一回來就還原成
    /// 使用者原本的值。每一句都是使用者設得出來、會讓這裡讀錯或害到他的：
    /// <list type="bullet">
    /// <item><c>XACT_ABORT</c> 開著時，連我們自己逾時都會把他的交易整個回復。</item>
    /// <item><c>IMPLICIT_TRANSACTIONS</c> 開著時，一句 <c>SELECT</c> 就替他開了一個交易。</item>
    /// <item><c>ROWCOUNT</c> 只讓目錄回前幾列，<c>TEXTSIZE</c> 把長文字切短；兩種 <c>STATISTICS</c>
    /// 在每一份結果後面多插一份計畫。</item>
    /// <item>隔離層級與 <c>LOCK_TIMEOUT</c> 管的是等別人：任何一條連線在交易裡建了暫存資料表，
    /// <c>tempdb</c> 的目錄就有列鎖著，而這裡等的是使用者的畫面。</item>
    /// </list>
    /// </remarks>
    private const string BorrowedPrologue =
        "SET STATISTICS XML OFF; SET STATISTICS PROFILE OFF; SET XACT_ABORT OFF; SET IMPLICIT_TRANSACTIONS OFF; " +
        "SET ROWCOUNT 0; SET TEXTSIZE -1; SET LOCK_TIMEOUT 1000; SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;\r\n";

    /// <summary>沒有參數的命令會變成一般批次，那時 <see cref="BorrowedPrologue"/> 就留在使用者身上了。</summary>
    private static readonly SqlQueryParameter ForcesNestedScope = new("@sqlAssist", DbType.Int32, 0);

    private readonly int _timeoutSeconds;

    /// <summary>連線借來多久了；自己開的為 null。</summary>
    private readonly Stopwatch? _borrowed;

    private readonly CancellationToken _cancellationToken;

    private SqlQuerySession(
        IDbConnection connection,
        bool isBorrowed,
        string step,
        string subject,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        Connection = connection;
        _borrowed = isBorrowed ? Stopwatch.StartNew() : null;
        Step = step;
        Subject = subject;
        _timeoutSeconds = timeoutSeconds;
        _cancellationToken = cancellationToken;
    }

    public IDbConnection Connection { get; }

    /// <summary>目前在做哪一步；失敗時寫進診斷，指得出是哪一條查詢。</summary>
    [Localizable(false)]
    public string Step { get; set; }

    /// <summary>這一輪問的是誰（資料庫、作業或物件）；與 <see cref="Step"/> 一起寫進診斷。</summary>
    public string Subject { get; set; }

    /// <summary>設了之後的每一條命令都在這個交易裡。</summary>
    public IDbTransaction? Transaction { get; set; }

    /// <summary>
    /// 開連線跑一輪；伺服器說不行時回 null 並記一筆，取消時丟 <see cref="OperationCanceledException"/>。
    /// </summary>
    /// <remarks>
    /// 只接 <see cref="DbException"/>：其餘例外是程式錯誤，該浮到平台邊界留下完整堆疊。
    /// 取消會讓伺服器回一個 <see cref="DbException"/>（使用者取消作業），那不是失敗，不記。
    /// </remarks>
    /// <param name="step">第一步的名稱；分好幾步的由 <paramref name="run"/> 改寫 <see cref="Step"/>。</param>
    /// <param name="subject">見 <see cref="Subject"/>；沒有單一主體時傳空字串。</param>
    /// <param name="failure">回 null 是因為伺服器說不行時，它說的那句話；其餘情形為 null。</param>
    public static T? TryRun<T>(
        ISqlConnectionSource connectionSource,
        [Localizable(false)] string step,
        string subject,
        int commandTimeoutSeconds,
        CancellationToken cancellationToken,
        Func<SqlQuerySession, T?> run,
        out DbException? failure)
        where T : class
    {
        if (connectionSource is null) throw new ArgumentNullException(nameof(connectionSource));

        return TryRun(connectionSource.OpenConnection, isBorrowed: false, step, subject, commandTimeoutSeconds, cancellationToken, run, out failure);
    }

    /// <summary>
    /// 在別人正在用的連線上跑一輪；不關它，也不留下任何設定。其餘同上。
    /// </summary>
    /// <remarks>
    /// 這條連線同一時間只能跑一條命令，呼叫端要確定它閒著。交易不受影響的前提是查詢本身不出錯：
    /// 型別轉不過去或欄名不存在這一類錯誤，不管怎麼設，SQL Server 都會回復整個交易。
    /// </remarks>
    /// <param name="timeoutSeconds">整輪的上限，不是每一條命令的：借出連線的人在等的是這一整段。</param>
    public static T? TryRunOn<T>(
        IDbConnection connection,
        [Localizable(false)] string step,
        string subject,
        int timeoutSeconds,
        CancellationToken cancellationToken,
        Func<SqlQuerySession, T?> run,
        out DbException? failure)
        where T : class
    {
        if (connection is null) throw new ArgumentNullException(nameof(connection));

        return TryRun(() => connection, isBorrowed: true, step, subject, timeoutSeconds, cancellationToken, run, out failure);
    }

    private static T? TryRun<T>(
        Func<IDbConnection> open,
        bool isBorrowed,
        string step,
        string subject,
        int timeoutSeconds,
        CancellationToken cancellationToken,
        Func<SqlQuerySession, T?> run,
        out DbException? failure)
        where T : class
    {
        if (run is null) throw new ArgumentNullException(nameof(run));

        failure = null;
        SqlQuerySession? session = null;

        try
        {
            var connection = open();
            using var owned = isBorrowed ? null : connection;
            session = new SqlQuerySession(connection, isBorrowed, step, subject, timeoutSeconds, cancellationToken);
            return run(session);
        }
        catch (DbException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (DbException exception)
        {
            var name = session?.Subject ?? subject;
            SqlMetadataFailure.Report((session?.Step ?? step) + (name.Length == 0 ? "" : "：" + name), exception);
            failure = exception;
            return null;
        }
    }

    /// <summary>不問原因的那一版；只有「有沒有拿到」重要時用。</summary>
    public static T? TryRun<T>(
        ISqlConnectionSource connectionSource,
        [Localizable(false)] string step,
        string subject,
        int commandTimeoutSeconds,
        CancellationToken cancellationToken,
        Func<SqlQuerySession, T?> run)
        where T : class =>
        TryRun(connectionSource, step, subject, commandTimeoutSeconds, cancellationToken, run, out _);

    /// <summary>送出一條查詢，把整個讀取器交給 <paramref name="read"/>。</summary>
    /// <param name="read">第二個引數是命令本身：提早收手的呼叫端要先 <c>Cancel</c> 再離開，否則關閉讀取器會把剩下的列讀完。</param>
    public T Read<T>(string commandText, Func<IDataReader, IDbCommand, T> read, params SqlQueryParameter[] parameters)
    {
        using var command = CreateCommand(commandText, parameters);
        using var cancel = _cancellationToken.Register(command.Cancel);
        using var reader = command.ExecuteReader();
        return read(reader, command);
    }

    /// <summary>逐列讀完；每一列都看一次取消。</summary>
    public void ForEach(string commandText, Action<IDataRecord> read, params SqlQueryParameter[] parameters) =>
        Read(
            commandText,
            (reader, _) =>
            {
                while (reader.Read())
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    read(reader);
                }

                return true;
            },
            parameters);

    /// <summary>逐列讀成一份清單。</summary>
    public List<T> ReadList<T>(string commandText, Func<IDataRecord, T> read, params SqlQueryParameter[] parameters)
    {
        var rows = new List<T>();
        ForEach(commandText, record => rows.Add(read(record)), parameters);
        return rows;
    }

    /// <summary>執行一句不回資料列的敘述。</summary>
    public void Execute(string commandText, params SqlQueryParameter[] parameters)
    {
        using var command = CreateCommand(commandText, parameters);
        using var cancel = _cancellationToken.Register(command.Cancel);
        command.ExecuteNonQuery();
    }

    private IDbCommand CreateCommand(string commandText, SqlQueryParameter[] parameters)
    {
        _cancellationToken.ThrowIfCancellationRequested();

        var command = Connection.CreateCommand();
        command.CommandText = _borrowed is null ? commandText : BorrowedPrologue + commandText;
        // 0 在驅動程式裡是不限時間，所以用完了也留一秒。
        command.CommandTimeout = _borrowed is null
            ? _timeoutSeconds
            : Math.Max(1, _timeoutSeconds - (int)_borrowed.Elapsed.TotalSeconds);

        if (Transaction is not null) command.Transaction = Transaction;

        foreach (var parameter in parameters)
        {
            AddParameter(command, parameter);
        }

        if (_borrowed is not null && parameters.Length == 0) AddParameter(command, ForcesNestedScope);

        return command;
    }

    /// <summary>掛上一個參數；整個 Metadata 只有這裡建立資料庫參數。</summary>
    public static void AddParameter(IDbCommand command, SqlQueryParameter parameter)
    {
        var target = command.CreateParameter();
        target.ParameterName = parameter.Name;
        target.DbType = parameter.Type;
        target.Value = parameter.Value ?? DBNull.Value;

        // 不指定長度時驅動程式照這一次的值取，同一條查詢每換一個長度就多一份執行計畫。
        // 超過四千字只能是 max，否則會被截斷；反過來一律用 max 也不行，它轉不成 sql_variant。
        if (parameter.Type == DbType.String)
        {
            target.Size = parameter.Value is string { Length: > MaximumSizedLength } ? -1 : MaximumSizedLength;
        }

        command.Parameters.Add(target);
    }

    /// <summary><c>nvarchar(n)</c> 的 <c>n</c> 最多寫得到多少。</summary>
    private const int MaximumSizedLength = 4000;
}

/// <summary>一個查詢參數；型別明著給，傳 NULL 時驅動程式推不出來。</summary>
internal readonly struct SqlQueryParameter
{
    public SqlQueryParameter(string name, DbType type, object? value)
    {
        Name = name;
        Type = type;
        Value = value;
    }

    public string Name { get; }

    public DbType Type { get; }

    public object? Value { get; }
}
