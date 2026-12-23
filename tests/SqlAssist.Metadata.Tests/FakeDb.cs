using System;
using System.Data;
using System.Diagnostics.CodeAnalysis;

namespace SqlAssist.Metadata.Tests;

/// <summary>
/// 已經開著的假連線：測試只寫自己在乎的那幾個成員。
/// </summary>
/// <remarks>
/// 產品用不到的成員一律擲 <see cref="NotSupportedException"/>，不安靜地回預設值：
/// 被叫到就表示產品換了用法，那時候要當場知道。
/// </remarks>
internal abstract class FakeDbConnection : IDbConnection
{
    [AllowNull] public string ConnectionString { get; set; } = string.Empty;

    public int ConnectionTimeout => 0;

    public virtual string Database { get; protected set; } = "Library";

    public ConnectionState State => ConnectionState.Open;

    public abstract IDbCommand CreateCommand();

    public virtual void ChangeDatabase(string databaseName) => throw new NotSupportedException();

    public virtual IDbTransaction BeginTransaction() => throw new NotSupportedException();

    public IDbTransaction BeginTransaction(IsolationLevel il) => BeginTransaction();

    public void Open()
    {
    }

    public void Close()
    {
    }

    public void Dispose()
    {
    }
}

/// <summary>只答得出資料列的假命令；其餘與 <see cref="FakeDbConnection"/> 同理。</summary>
internal abstract class FakeDbCommand : IDbCommand
{
    [AllowNull] public string CommandText { get; set; } = string.Empty;

    public int CommandTimeout { get; set; }

    public CommandType CommandType { get; set; }

    public IDbConnection? Connection { get; set; }

    public IDbTransaction? Transaction { get; set; }

    public UpdateRowSource UpdatedRowSource { get; set; }

    public virtual IDataParameterCollection Parameters => throw new NotSupportedException();

    public virtual IDbDataParameter CreateParameter() => throw new NotSupportedException();

    public abstract IDataReader ExecuteReader();

    public IDataReader ExecuteReader(CommandBehavior behavior) => ExecuteReader();

    public virtual int ExecuteNonQuery() => throw new NotSupportedException();

    public object ExecuteScalar() => throw new NotSupportedException();

    public void Prepare() => throw new NotSupportedException();

    public void Cancel()
    {
    }

    public void Dispose()
    {
    }
}
