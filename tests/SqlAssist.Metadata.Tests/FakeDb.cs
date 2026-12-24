using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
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

    public virtual void Dispose()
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

internal sealed class FakeParameter : IDbDataParameter
{
    public byte Precision { get; set; }

    public byte Scale { get; set; }

    public int Size { get; set; }

    public DbType DbType { get; set; }

    public ParameterDirection Direction { get; set; } = ParameterDirection.Input;

    public bool IsNullable => true;

    [AllowNull] public string ParameterName { get; set; } = string.Empty;

    [AllowNull] public string SourceColumn { get; set; } = string.Empty;

    public DataRowVersion SourceVersion { get; set; }

    public object? Value { get; set; }
}

/// <summary>
/// 只夠這幾條查詢用的參數集合。
/// </summary>
/// <remarks>
/// <see cref="IDataParameterCollection"/> 帶著整個 <see cref="IList"/>，但索引那一層只會
/// <c>Add</c>；其餘成員留成 <see cref="NotSupportedException"/>，多寫的那幾行沒有人會執行到，
/// 而它們一旦被叫到就表示產品換了用法，那時候要當場知道。
/// </remarks>
internal sealed class FakeParameterCollection : IDataParameterCollection
{
    private readonly List<IDbDataParameter> _parameters = new();

    public object this[string parameterName]
    {
        get => _parameters[IndexOf(parameterName)];
        set => throw new NotSupportedException();
    }

    public object? this[int index]
    {
        get => _parameters[index];
        set => throw new NotSupportedException();
    }

    public bool IsFixedSize => false;

    public bool IsReadOnly => false;

    public int Count => _parameters.Count;

    public bool IsSynchronized => false;

    public object SyncRoot => _parameters;

    public int Add(object? value)
    {
        _parameters.Add((IDbDataParameter)(value ?? throw new ArgumentNullException(nameof(value))));
        return _parameters.Count - 1;
    }

    public bool Contains(string parameterName) => IndexOf(parameterName) >= 0;

    public bool Contains(object? value) => value is IDbDataParameter parameter && _parameters.Contains(parameter);

    public void Clear() => _parameters.Clear();

    public int IndexOf(string parameterName)
    {
        for (var index = 0; index < _parameters.Count; index++)
        {
            if (string.Equals(_parameters[index].ParameterName, parameterName, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    public int IndexOf(object? value) => value is IDbDataParameter parameter ? _parameters.IndexOf(parameter) : -1;

    public void Insert(int index, object? value) => throw new NotSupportedException();

    public void Remove(object? value) => throw new NotSupportedException();

    public void RemoveAt(string parameterName) => throw new NotSupportedException();

    public void RemoveAt(int index) => _parameters.RemoveAt(index);

    public void CopyTo(Array array, int index) => throw new NotSupportedException();

    public IEnumerator GetEnumerator() => _parameters.GetEnumerator();
}

/// <summary><see cref="DbException"/> 是抽象的，測試要自己給一個具體型別。</summary>
/// <remarks>
/// 刻意<b>不</b>帶錯誤碼：連不上與逾時在真實驅動程式上給的是網路層那一族，
/// 而產品那一層應該把它們判成「說不出是哪一種」。帶了碼就量不到那條路。
/// </remarks>
internal sealed class UnreachableServerException : DbException
{
    internal UnreachableServerException()
        : base("連不上伺服器。")
    {
    }
}

/// <summary>
/// 伺服器明說「權限不足」的那一種失敗。
/// </summary>
/// <remarks>
/// 形狀照 <c>SqlException</c>：<see cref="Number"/> 是第一個錯誤的編號，
/// <see cref="Errors"/> 是整批。產品那一層靠反射讀它們（Metadata 不參照任何
/// SqlClient，而且執行期真正丟出來的是 <c>Microsoft.Data.SqlClient</c> 那一份），
/// 所以這裡與那邊一樣是 <c>public</c> 型別上的 <c>public</c> 屬性——
/// 反射讀得到才量得到東西。
///
/// 916 是「這個登入進不了那個資料庫」，正是跨資料庫搜尋最常撞到的那一個。
/// </remarks>
public sealed class PermissionDeniedException : DbException
{
    public PermissionDeniedException(string databaseName)
        : base("伺服器主體無法在目前的安全性內容下存取資料庫 " + databaseName + "。")
    {
        Errors = new[] { new FakeSqlError(916) };
    }

    public int Number => 916;

    /// <summary>整批錯誤；真實的 <c>SqlException</c> 在權限被拒時常常不只一列。</summary>
    public IReadOnlyList<FakeSqlError> Errors { get; }
}

/// <summary>
/// 只有 <c>Number</c>、沒有錯誤清單的那一種。
/// </summary>
/// <remarks>
/// 產品那一層先問 <c>Errors</c>、問不到才問頂層的 <c>Number</c>，而兩條路各自都要有東西
/// 量得到。全部的假例外都帶清單的話，後面那一條寫錯了也不會有任何一條測試變紅。
/// </remarks>
public sealed class NumberOnlyDeniedException : DbException
{
    public NumberOnlyDeniedException(string subject)
        : base("使用者沒有執行這個動作的權限：" + subject + "。")
    {
    }

    /// <summary>229 是「物件上的 SELECT 權限被拒」。</summary>
    public int Number => 229;
}

/// <summary><c>SqlError</c> 的形狀：反射只讀得到 <c>Number</c>，其餘不必有。</summary>
public sealed class FakeSqlError
{
    public FakeSqlError(int number)
    {
        Number = number;
    }

    public int Number { get; }
}
