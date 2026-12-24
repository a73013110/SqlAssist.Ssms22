using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using SqlAssist.Metadata.Querying;
using SqlAssist.Metadata.Sampling;

namespace SqlAssist.Metadata.Tests.Sampling;

/// <summary>只答兩件事的伺服器：這張表多大，以及讀資料那一條回哪些列。</summary>
internal sealed class FakeSampleServer : ISqlConnectionSource
{
    private readonly Queue<object?[][]> _answers = new();

    public FakeSampleServer(long? rows = null, long? pages = null)
    {
        Rows = rows;
        Pages = pages;
    }

    private long? Rows { get; }

    private long? Pages { get; }

    /// <summary>讀資料的本文，照送出的順序。</summary>
    public List<string> Queries { get; } = new();

    /// <summary>最後一條命令給多少秒。</summary>
    public int Timeout { get; private set; }

    public bool AskedForSize { get; private set; }

    /// <summary>設了就在讀資料那一步丟出去。</summary>
    public DbException? Failure { get; set; }

    public string CacheKey => "LIBSQL01|Library";

    public string ServerCacheKey => "LIBSQL01";

    public string DatabaseName => "Library";

    /// <summary>下一條讀資料的查詢回這些列；沒有排的回零列。</summary>
    public FakeSampleServer Answer(params object?[][] rows)
    {
        _answers.Enqueue(rows);
        return this;
    }

    public IDbConnection OpenConnection() => new Connection(this);

    private sealed class Connection : FakeDbConnection
    {
        private readonly FakeSampleServer _server;

        public Connection(FakeSampleServer server) => _server = server;

        public override IDbCommand CreateCommand() => new Command(_server);
    }

    private sealed class Command : FakeDbCommand
    {
        private readonly FakeSampleServer _server;
        private readonly FakeParameterCollection _parameters = new();

        public Command(FakeSampleServer server) => _server = server;

        public override IDataParameterCollection Parameters => _parameters;

        public override IDbDataParameter CreateParameter() => new FakeParameter();

        public override IDataReader ExecuteReader()
        {
            _server.Timeout = CommandTimeout;

            if (CommandText == SqlRowSampleQueries.Size)
            {
                _server.AskedForSize = true;
                return Read(new[] { new object?[] { _server.Rows, _server.Pages } }, typeof(long), 2);
            }

            _server.Queries.Add(CommandText);
            if (_server.Failure is { } failure) throw failure;

            var rows = _server._answers.Count > 0 ? _server._answers.Dequeue() : Array.Empty<object?[]>();
            return Read(rows, typeof(object), rows.Length == 0 ? 1 : rows[0].Length);
        }

        private static IDataReader Read(object?[][] rows, Type type, int columns)
        {
            using var table = new DataTable();
            for (var index = 0; index < columns; index++) table.Columns.Add("c" + index, type);
            foreach (var row in rows) table.Rows.Add(row);
            return table.CreateDataReader();
        }
    }
}
