using System;
using System.Data;
using SqlAssist.Ssms22.Connections;
using Xunit;

namespace SqlAssist.Ssms22.Tests.Connections;

/// <summary>從 SSMS 的查詢視窗借連線：什麼時候不借，借了要怎麼還。</summary>
/// <remarks>SSMS 的控制項在這裡是同名成員的替身：產品只靠名稱認它們。</remarks>
public sealed class SqlWindowSessionTests
{
    /// <summary>SSMS 的連線不丟伺服器錯誤；照原樣用的話，寫錯的條件會變成「讀到 0 列」。</summary>
    [Fact]
    public void 借用期間錯誤改成丟例外_用完還原()
    {
        var connection = new SqlConnection();
        var session = SqlWindowSession.Read(new Editor(connection));

        var seen = session.Use(borrowed =>
        {
            Assert.Same(connection, borrowed);
            return connection.FireInfoMessageEventOnUserErrors.ToString();
        });

        Assert.Equal(bool.FalseString, seen);
        Assert.True(connection.FireInfoMessageEventOnUserErrors);
        Assert.False(connection.WasClosed);

        Assert.Throws<InvalidOperationException>(() => session.Use<string>(_ => throw new InvalidOperationException()));
        Assert.True(connection.FireInfoMessageEventOnUserErrors);
    }

    [Fact]
    public void 本來就會丟例外的連線維持原樣()
    {
        var connection = new SqlConnection { FireInfoMessageEventOnUserErrors = false };

        SqlWindowSession.Read(new Editor(connection)).Use(_ => "");

        Assert.False(connection.FireInfoMessageEventOnUserErrors);
    }

    [Fact]
    public void 正在執行時不借()
    {
        var session = SqlWindowSession.Read(new Editor(new SqlConnection()) { IsExecuting = true });

        Assert.True(session.IsBusy);
        Assert.Null(session.Use<string>(_ => throw new InvalidOperationException()));
    }

    /// <summary>少了任何一個認得的成員都不猜：猜錯的代價是使用者的查詢失敗，或把錯誤說成沒有資料。</summary>
    [Fact]
    public void 認不出來的視窗或連線不借()
    {
        foreach (var editor in new object[]
                 {
                     new object(),
                     new Editor(null),
                     new Editor(new SqlConnection { State = ConnectionState.Closed }),
                     new Editor(new MultiServerSqlConnection()),
                     new Editor(new Renamed.SqlConnection())
                 })
        {
            var session = SqlWindowSession.Read(editor);

            Assert.False(session.IsBusy);
            Assert.Null(session.Use<string>(_ => throw new InvalidOperationException()));
        }

        Assert.Null(default(SqlWindowSession).Use<string>(_ => throw new InvalidOperationException()));
    }

    /// <summary>連線宣告在基底，與 SSMS 相同。</summary>
    private abstract class EditorBase
    {
        protected IDbConnection? m_connection;
    }

    private sealed class Editor : EditorBase
    {
        public Editor(IDbConnection? connection) => m_connection = connection;

        internal bool IsExecuting { get; set; }
    }

    private abstract class Connection : IDbConnection
    {
        public string ConnectionString { get; set; } = "";

        public int ConnectionTimeout => 0;

        public string Database => "Library";

        public ConnectionState State { get; set; } = ConnectionState.Open;

        public bool WasClosed { get; private set; }

        public IDbTransaction BeginTransaction() => throw new NotSupportedException();

        public IDbTransaction BeginTransaction(IsolationLevel il) => throw new NotSupportedException();

        public void ChangeDatabase(string databaseName) => throw new NotSupportedException();

        public void Close() => WasClosed = true;

        public IDbCommand CreateCommand() => throw new NotSupportedException();

        public void Dispose() => WasClosed = true;

        public void Open() => throw new NotSupportedException();
    }

    private sealed class SqlConnection : Connection
    {
        public bool FireInfoMessageEventOnUserErrors { get; set; } = true;
    }

    private sealed class MultiServerSqlConnection : Connection
    {
        public bool FireInfoMessageEventOnUserErrors { get; set; } = true;
    }

    private static class Renamed
    {
        /// <summary>改版後沒有那個設定的連線。</summary>
        internal sealed class SqlConnection : Connection
        {
        }
    }
}
