using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;

namespace SqlAssist.Metadata.Tests.Sampling;

/// <summary>查詢視窗自己的連線：第一條命令問暫存資料表長什麼樣子，之後的都是讀資料。</summary>
internal sealed class FakeWindowConnection : FakeDbConnection
{
    private readonly Queue<object?[][]> _answers = new();

    /// <summary>這條連線上有哪些欄位；null 代表沒有這張表。</summary>
    public (string Name, string Type)[]? Columns { get; set; } = { ("LoanNo", "int"), ("ReaderNo", "varchar") };

    /// <summary>哪一欄是計算資料行；null 代表沒有。</summary>
    public string? ComputedColumn { get; set; }

    public int OpenTransactions { get; set; }

    /// <summary><c>NOEXEC</c>、<c>SHOWPLAN</c>：命令送得出去，一列都不會回來。</summary>
    public bool Executes { get; set; } = true;

    public (long? Rows, long? Pages) Size { get; set; } = (2, 1);

    public DbException? Failure { get; set; }

    public List<Command> Commands { get; } = new();

    public bool IsDisposed { get; private set; }

    public FakeWindowConnection Answer(params object?[][] rows)
    {
        _answers.Enqueue(rows);
        return this;
    }

    public override IDbCommand CreateCommand() => new Command(this);

    public override void Dispose() => IsDisposed = true;

    private IDataReader Execute(Command command)
    {
        Commands.Add(command);

        if (Commands.Count == 1)
        {
            if (!Executes) return Read(Table(2, typeof(int)));

            var isMissing = Columns is null;
            return Read(
                Table(2, typeof(int), new object?[] { isMissing ? null : -7, OpenTransactions }),
                ColumnTable(),
                Table(10, typeof(object)),
                Table(2, typeof(long), new object?[] { Size.Rows, Size.Pages }));
        }

        if (Failure is { } failure) throw failure;

        var rows = _answers.Count > 0 ? _answers.Dequeue() : Array.Empty<object?[]>();
        return Read(Table(rows.Length == 0 ? 1 : rows[0].Length, typeof(object), rows));
    }

    private DataTable ColumnTable()
    {
        var types = new[]
        {
            typeof(int), typeof(string), typeof(string), typeof(short), typeof(byte), typeof(byte),
            typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(string), typeof(string), typeof(bool)
        };
        var table = new DataTable();
        for (var index = 0; index < types.Length; index++) table.Columns.Add("c" + index, types[index]);

        foreach (var (column, order) in (Columns ?? Array.Empty<(string, string)>()).Select((column, order) => (column, order)))
        {
            table.Rows.Add(
                order + 1, column.Item1, column.Item2, (short)10, (byte)0, (byte)0, true, false, column.Item1 == ComputedColumn, order == 0, null, null, false);
        }

        return table;
    }

    private static DataTable Table(int columns, Type type, params object?[][] rows)
    {
        var table = new DataTable();
        for (var index = 0; index < columns; index++) table.Columns.Add("c" + index, type);
        foreach (var row in rows) table.Rows.Add(row);
        return table;
    }

    private static IDataReader Read(params DataTable[] tables) => new DataTableReader(tables);

    internal sealed class Command : FakeDbCommand
    {
        private readonly FakeWindowConnection _connection;
        private readonly FakeParameterCollection _parameters = new();

        public Command(FakeWindowConnection connection) => _connection = connection;

        public override IDataParameterCollection Parameters => _parameters;

        public override IDbDataParameter CreateParameter() => new FakeParameter();

        public override IDataReader ExecuteReader() => _connection.Execute(this);
    }
}
