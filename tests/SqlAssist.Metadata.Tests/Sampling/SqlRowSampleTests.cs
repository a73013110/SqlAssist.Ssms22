using System;
using System.Data.Common;
using System.Linq;
using System.Threading;
using SqlAssist.Core.Localization;
using SqlAssist.Core.Sampling;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Sampling;
using Xunit;

namespace SqlAssist.Metadata.Tests.Sampling;

/// <summary>資料預覽向伺服器要多少、怎麼要，以及讀回來的值怎麼呈現。</summary>
public sealed class SqlRowSampleTests
{
    private static readonly SqlColumnInfo LoanNo = Column("LoanNo", "int", isPrimaryKey: true, isNullable: false);

    private static readonly SqlColumnInfo ReaderNo = Column("ReaderNo", "varchar", maxLength: 10);

    private static readonly SqlColumnInfo Note = Column("Note", "nvarchar", maxLength: -1);

    [Fact]
    public void 小表整張讀()
    {
        var server = new FakeSampleServer(rows: 3, pages: 1).Answer(new object?[] { 1, "R1" }, new object?[] { 2, null });

        var sample = Load(server, Table(LoanNo, ReaderNo)).Sample!;

        Assert.Equal(SqlRowSampleScope.Whole, sample.Scope);
        Assert.DoesNotContain("TABLESAMPLE", Assert.Single(server.Queries));
        Assert.DoesNotContain("NEWID", server.Queries[0]);
        Assert.False(sample.CanDrawAgain);
        Assert.Equal(SqlRowSampleLoader.TimeoutSeconds, server.Timeout);
    }

    /// <summary>頁數不多但列數多：不抽頁，逐列擲骰子，才不會只看到最前面那一段。</summary>
    [Fact]
    public void 中型表逐列隨機()
    {
        var server = new FakeSampleServer(rows: 5000, pages: 40).Answer(new object?[] { 1 });

        var sample = Load(server, Table(LoanNo)).Sample!;

        Assert.Equal(SqlRowSampleScope.Random, sample.Scope);
        Assert.True(sample.CanDrawAgain);
        Assert.Equal(5000, sample.EstimatedRows);
        Assert.DoesNotContain("TABLESAMPLE", server.Queries[0]);
        Assert.Contains("CHECKSUM(NEWID(), [LoanNo]))) % 5000 < 260", server.Queries[0]);
    }

    /// <summary>不論多大都只讀大約兩百頁，而且不排序。</summary>
    [Fact]
    public void 大表只抽一部分的頁()
    {
        var server = new FakeSampleServer(rows: 10_000_000, pages: 400_000).Answer(new object?[] { 1 });

        Load(server, Table(LoanNo));

        Assert.Contains("TABLESAMPLE SYSTEM (0.05 PERCENT)", server.Queries[0]);
        Assert.Contains("% 5000 < 260", server.Queries[0]);
        Assert.DoesNotContain("ORDER BY", server.Queries[0]);
        Assert.Contains("OPTION (MAXDOP 1)", server.Queries[0]);
    }

    /// <summary>抽到的全是刪除後留下的空頁時改從頭讀，不說成沒有資料。</summary>
    [Fact]
    public void 抽不到任何列就從頭讀()
    {
        var server = new FakeSampleServer(rows: 1_000_000, pages: 400_000).Answer().Answer(new object?[] { 1 });

        var sample = Load(server, Table(LoanNo)).Sample!;

        Assert.Single(sample.Rows);
        Assert.Equal(2, server.Queries.Count);
        Assert.DoesNotContain("TABLESAMPLE", server.Queries[1]);
    }

    [Fact]
    public void 檢視不問大小也不抽頁()
    {
        var server = new FakeSampleServer().Answer(Enumerable.Range(0, 200).Select(index => new object?[] { index }).ToArray());

        var sample = Load(server, Structure(SqlObjectKind.View, null, LoanNo)).Sample!;

        Assert.False(server.AskedForSize);
        Assert.Equal(SqlRowSampleScope.First, sample.Scope);
        Assert.Null(sample.EstimatedRows);
        Assert.True(sample.IsFull);
    }

    [Theory]
    [InlineData("ReaderNo = 'R1'", false, true)]
    [InlineData("Note LIKE N'%遲還%'", true, false)]
    public void 有條件時沒有索引可用才只看一部分(string text, bool sampled, bool seekable)
    {
        var index = new SqlIndexInfo(2, "IX_Loan_ReaderNo", new[] { new SqlIndexColumn("ReaderNo") });
        var server = new FakeSampleServer(rows: 10_000_000, pages: 400_000).Answer(new object?[] { 1, "R1", null });

        var sample = Load(server, Structure(SqlObjectKind.Table, new[] { index }, LoanNo, ReaderNo, Note), text).Sample!;

        Assert.Equal(sampled, server.Queries[0].Contains("TABLESAMPLE SYSTEM (0.5 PERCENT)"));
        Assert.Equal(sampled, sample.CanSearchWhole);
        Assert.Equal(seekable, sample.Scope == SqlRowSampleScope.Whole);
        Assert.DoesNotContain("NEWID", server.Queries[0]);
        Assert.Contains("WHERE (\r\n" + text + "\r\n)", server.Queries[0]);
    }

    /// <summary>篩選索引只涵蓋一部分的列，不能當成整張表都找得到。</summary>
    [Fact]
    public void 篩選索引不算有索引()
    {
        var index = new SqlIndexInfo(
            2, "IX_Loan_Open", new[] { new SqlIndexColumn("ReaderNo") }, filterDefinition: "([ReturnedAt] IS NULL)");
        var server = new FakeSampleServer(rows: 10_000_000, pages: 400_000);

        Load(server, Structure(SqlObjectKind.Table, new[] { index }, LoanNo, ReaderNo), "ReaderNo = 'R1'");

        Assert.Contains("TABLESAMPLE", server.Queries[0]);
    }

    [Fact]
    public void 使用者要求時整張表找並多給時間()
    {
        var server = new FakeSampleServer(rows: 10_000_000, pages: 400_000);

        var sample = Load(server, Table(LoanNo, Note), "Note IS NOT NULL", searchWhole: true).Sample!;

        Assert.DoesNotContain("TABLESAMPLE", server.Queries[0]);
        Assert.Equal(SqlRowSampleLoader.SearchWholeTimeoutSeconds, server.Timeout);
        Assert.False(sample.CanSearchWhole);
    }

    /// <summary>連線已經在那個資料庫上；名稱裡的方括號照樣跳脫。</summary>
    [Fact]
    public void 名稱都加方括號()
    {
        var server = new FakeSampleServer(rows: 1, pages: 1);
        var target = new SqlObjectInfo(1, "dbo", "Loan]; DROP TABLE dbo.Copy; --", SqlObjectKind.Table, "LibArchive");

        Load(server, new SqlObjectStructure(new SqlObjectDetail(target, new[] { Column("a]b", "int") })));

        Assert.Contains("    [a]]b]\r\nFROM [dbo].[Loan]]; DROP TABLE dbo.Copy; --]\r\n", server.Queries[0]);
    }

    [Theory]
    [InlineData("nvarchar", -1, "SUBSTRING([c], 1, 201)")]
    [InlineData("ntext", 16, "SUBSTRING([c], 1, 201)")]
    [InlineData("nvarchar", 100, "[c]")]
    [InlineData("xml", -1, "SUBSTRING(CONVERT(nvarchar(max), [c]), 1, 201)")]
    [InlineData("sql_variant", 8016, "SUBSTRING(CASE WHEN SQL_VARIANT_PROPERTY([c], 'BaseType') IN ('binary', 'varbinary') THEN CONVERT(nvarchar(max), CONVERT(varbinary(8000), [c]), 1) ELSE CONVERT(nvarchar(max), [c], 121) END, 1, 201)")]
    [InlineData("geography", -1, "SUBSTRING(CONVERT(nvarchar(max), [c], 121), 1, 201)")]
    [InlineData("varbinary", -1, "DATALENGTH([c])")]
    [InlineData("varbinary", 16, "[c]")]
    [InlineData("datetime2", 8, "[c]")]
    public void 只向伺服器要看得到的部分(string type, short length, string expected) =>
        Assert.Equal(expected, SqlRowSampleColumn.Create(Column("c", type, length), isEncrypted: false).Projection);

    [Fact]
    public void 太長的數字走文字再還原()
    {
        var column = SqlRowSampleColumn.Create(Column("Fine", "decimal", precision: 38), isEncrypted: false);
        var value = column.Normalize("12345678901234567890123456789012.5");

        Assert.Equal("CONVERT(varchar(50), [Fine])", column.Projection);
        Assert.Equal("12345678901234567890123456789012.5", column.Display(value));
        Assert.Equal("Fine = 12345678901234567890123456789012.5", column.BuildCondition(value, exclude: false));
    }

    [Fact]
    public void 加密的欄位只說有沒有值()
    {
        using var language = SqlText.Use(SqlLanguage.Find("en")!);
        var structure = new SqlObjectStructure(new SqlObjectDetail(Loan, new[] { LoanNo, ReaderNo }))
        {
            ColumnProtections = new[] { new SqlColumnProtection("ReaderNo", encryptionKeyName: "CEK_Library") }
        };

        var column = new SqlRowSampleSource(structure).Columns[1];

        Assert.Equal("CONVERT(bit, CASE WHEN [ReaderNo] IS NULL THEN NULL ELSE 1 END)", column.Projection);
        Assert.Equal("Encrypted", column.Display(true));
        Assert.Null(column.BuildCondition(true, exclude: false));
        Assert.Equal("ReaderNo IS NULL", column.BuildCondition(null, exclude: false));
    }

    /// <summary>圖形資料表的內部欄位列得出來卻不能選取，留著整句都會失敗。</summary>
    [Fact]
    public void 不選圖形資料表的內部欄位()
    {
        var source = new SqlRowSampleSource(Table(
            Column("graph_id_0123456789ABCDEF0123456789ABCDEF", "bigint"),
            Column("$node_id_0123456789ABCDEF0123456789ABCDEF", "nvarchar", 2000),
            Column("graph_id", "int")));

        Assert.Equal(new[] { "$node_id_0123456789ABCDEF0123456789ABCDEF", "graph_id" }, source.Columns.Select(column => column.Name));
    }

    [Fact]
    public void 條件用字面值寫出來()
    {
        var reader = SqlRowSampleColumn.Create(ReaderNo, isEncrypted: false);
        var note = SqlRowSampleColumn.Create(Note, isEncrypted: false);
        var loan = SqlRowSampleColumn.Create(LoanNo, isEncrypted: false);

        Assert.Equal("ReaderNo = 'O''Brien'", reader.BuildCondition("O'Brien", exclude: false));
        Assert.Equal("(ReaderNo <> 'R1' OR ReaderNo IS NULL)", reader.BuildCondition("R1", exclude: true));
        Assert.Equal("LoanNo <> 7", loan.BuildCondition(7, exclude: true));
        Assert.Equal("ReaderNo IS NOT NULL", reader.BuildCondition(null, exclude: true));
        Assert.Equal("Note = N'遲還'", note.BuildCondition("遲還", exclude: false));

        // 只讀回前面一段：拿那一段去比會一列都找不到。
        Assert.Null(note.BuildCondition(new string('長', 201), exclude: false));
        Assert.Equal(new string('長', 200) + "…", note.Display(new string('長', 201)));
    }

    [Theory]
    [InlineData("datetime2", "2024-03-04T05:06:07.0890000", "2024-03-04 05:06:07.089")]
    [InlineData("datetime", "2024-03-04T00:00:00", "2024-03-04 00:00:00")]
    [InlineData("date", "2024-03-04T00:00:00", "2024-03-04")]
    public void 日期不帶多餘的零(string type, string value, string expected) =>
        Assert.Equal(
            expected,
            SqlRowSampleColumn.Create(Column("Due", type), isEncrypted: false)
                .Display(DateTime.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>空字串與 <c>NULL</c> 分得出來；定長文字補滿的空白不算資料。</summary>
    [Fact]
    public void 整欄沒有值時標成空欄()
    {
        var server = new FakeSampleServer(rows: 2, pages: 1)
            .Answer(new object?[] { 1, null, "   " }, new object?[] { 2, DBNull.Value, "" });

        var sample = Load(server, Table(LoanNo, ReaderNo, Column("Shelf", "char", 3))).Sample!;

        Assert.False(sample.IsEmptyColumn(0));
        Assert.True(sample.IsEmptyColumn(1));
        Assert.True(sample.IsEmptyColumn(2));
        Assert.Null(sample.Rows[0].Text(1));
        Assert.Equal("", sample.Rows[0].Text(2));
    }

    [Fact]
    public void 沒有資料列時不說任何一欄是空的() =>
        Assert.False(Load(new FakeSampleServer(rows: 0, pages: 0), Table(LoanNo)).Sample!.IsEmptyColumn(0));

    [Fact]
    public void 排序照值不照字面()
    {
        var sample = Load(
            new FakeSampleServer(rows: 3, pages: 1).Answer(new object?[] { 10 }, new object?[] { 9 }, new object?[] { null }),
            Table(LoanNo)).Sample!;

        var sorted = sample.Rows.OrderBy(row => row, System.Collections.Generic.Comparer<SqlRowSampleRow>.Create(
            (left, right) => SqlRowSampleRow.Compare(left, right, 0)));

        Assert.Equal(new[] { null, "9", "10" }, sorted.Select(row => row.Text(0)));
    }

    [Theory]
    [InlineData(-2, SqlRowSampleFailureKind.Timeout)]
    [InlineData(229, SqlRowSampleFailureKind.Denied)]
    [InlineData(207, SqlRowSampleFailureKind.Server)]
    public void 失敗分得出原因(int number, SqlRowSampleFailureKind expected)
    {
        var server = new FakeSampleServer(rows: 1, pages: 1) { Failure = new NumberedException(number) };

        var result = Load(server, Table(LoanNo));

        Assert.Null(result.Sample);
        Assert.Equal(expected, result.Failure);
        Assert.Equal("訊息 " + number, result.Message);
    }

    [Fact]
    public void 取消不算失敗()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var server = new FakeSampleServer(rows: 1, pages: 1) { Failure = new NumberedException(0) };

        Assert.ThrowsAny<OperationCanceledException>(() => SqlRowSampleLoader.Load(
            server, new SqlRowSampleRequest(new SqlRowSampleSource(Table(LoanNo)), SqlRowCondition.None), cancellation.Token));
    }

    [Theory]
    [InlineData(SqlObjectKind.Table, null, true)]
    [InlineData(SqlObjectKind.View, null, true)]
    [InlineData(SqlObjectKind.Table, "LIBSQL02", false)]
    [InlineData(SqlObjectKind.TableType, null, false)]
    [InlineData(SqlObjectKind.TemporaryTable, null, true)]
    [InlineData(SqlObjectKind.TableVariable, null, false)]
    [InlineData(SqlObjectKind.CommonTableExpression, null, false)]
    [InlineData(SqlObjectKind.InlineTableFunction, null, false)]
    public void 只有這台伺服器上已經有列的物件看得到資料(SqlObjectKind kind, string? serverName, bool expected) =>
        Assert.Equal(expected, SqlRowSampleSource.Supports(new SqlObjectStructure(new SqlObjectDetail(
            new SqlObjectInfo(1, "dbo", "Loan", kind, serverName is null ? null : "Library", serverName), new[] { LoanNo }))));

    /// <summary>暫存資料表手上的欄位來自指令碼，讀不出來不代表沒有；其他的沒有欄位就是沒有東西可讀。</summary>
    [Theory]
    [InlineData(SqlObjectKind.Table, false)]
    [InlineData(SqlObjectKind.TemporaryTable, true)]
    public void 讀不出欄位時只有暫存資料表照樣看得到資料(SqlObjectKind kind, bool expected) =>
        Assert.Equal(expected, SqlRowSampleSource.Supports(
            new SqlObjectStructure(new SqlObjectDetail(new SqlObjectInfo(1, "", "#Loan", kind)))));

    [Fact]
    public void 主索引鍵排最前面_其餘照資料表的次序()
    {
        var source = new SqlRowSampleSource(Table(Note, Column("BranchNo", "int", isPrimaryKey: true), ReaderNo, LoanNo));

        Assert.Equal(new[] { "BranchNo", "LoanNo", "Note", "ReaderNo" }, source.Columns.Select(column => column.Name));
        Assert.Equal(2, source.KeyColumnCount);
        Assert.Equal(0, new SqlRowSampleSource(Table(Note)).KeyColumnCount);
    }

    /// <summary>看的人靠這一句決定能不能下結論；抽樣的結果不能說成全部。</summary>
    [Theory]
    [InlineData(3, SqlRowSampleScope.Whole, "", null, "全部 3 列", "All rows: 3")]
    [InlineData(200, SqlRowSampleScope.First, "", null, "最前面 200 列，不一定看得出平常的樣子", "First rows: 200; they may not be typical of the table")]
    [InlineData(200, SqlRowSampleScope.Random, "", 1_234_567L, "隨機取樣 200 列，整張約 1,234,567 列", "Random sample: 200 of about 1,234,567 rows")]
    [InlineData(200, SqlRowSampleScope.Random, "", null, "隨機取樣 200 列", "Random sample: 200 rows")]
    [InlineData(5, SqlRowSampleScope.Whole, "LoanNo > 1", null, "符合條件的共 5 列", "Matching rows: 5")]
    [InlineData(200, SqlRowSampleScope.Whole, "LoanNo > 1", null, "符合條件的前 200 列，後面可能還有", "First matching rows: 200; there may be more")]
    [InlineData(200, SqlRowSampleScope.Random, "LoanNo > 1", null, "符合條件的 200 列，後面可能還有", "Matching rows: 200; there may be more")]
    [InlineData(5, SqlRowSampleScope.Random, "LoanNo > 1", null, "只看過一部分資料，其中 5 列符合", "Matching rows: 5; only part of the data was searched")]
    public void 摘要說得出這一批代表多少(
        int rows, SqlRowSampleScope scope, string condition, long? total, string chinese, string english)
    {
        var sample = new SqlRowSample(
            new SqlRowSampleRequest(new SqlRowSampleSource(Table(LoanNo)), SqlRowCondition.TryParse(condition, out _)!),
            scope, total, Enumerable.Range(1, rows).Select(index => new object?[] { index }).ToArray());

        Assert.Equal(chinese, sample.Summary);
        using (SqlText.Use(SqlLanguage.Find("en")!)) Assert.Equal(english, sample.Summary);
    }

    [Fact]
    public void 開新查詢帶著條件與資料庫()
    {
        Assert.Equal(
            "SELECT TOP (200) *\nFROM [LibArchive].[dbo].[Loan]\nWHERE LoanNo = 1 -- 備註\n;\n",
            SqlRowQueryScript.Build(Loan, "LibArchive", SqlRowCondition.TryParse("LoanNo = 1 -- 備註", out _)!, "\n"));
        Assert.Equal("SELECT TOP (200) *\nFROM [dbo].[Loan]\n;\n", SqlRowQueryScript.Build(Loan, null, SqlRowCondition.None, "\n"));
    }

    private static readonly SqlObjectInfo Loan = new(1, "dbo", "Loan", SqlObjectKind.Table);

    private static SqlRowSampleResult Load(
        FakeSampleServer server, SqlObjectStructure structure, string condition = "", bool searchWhole = false) =>
        SqlRowSampleLoader.Load(
            server, new SqlRowSampleRequest(
                new SqlRowSampleSource(structure), SqlRowCondition.TryParse(condition, out _)!, searchWhole));

    private static SqlObjectStructure Table(params SqlColumnInfo[] columns) => Structure(SqlObjectKind.Table, null, columns);

    private static SqlObjectStructure Structure(SqlObjectKind kind, SqlIndexInfo[]? indexes, params SqlColumnInfo[] columns) =>
        new(new SqlObjectDetail(new SqlObjectInfo(1, "dbo", "Loan", kind), columns), indexes);

    private static SqlColumnInfo Column(
        string name, string type, short maxLength = 0, byte precision = 0, bool isPrimaryKey = false, bool isNullable = true) =>
        new(1, name, type, isNullable, false, false, isPrimaryKey, script: new SqlColumnScriptDetail(type, maxLength, precision, 0));

    private sealed class NumberedException : DbException
    {
        public NumberedException(int number)
            : base("訊息 " + number) => Number = number;

        public int Number { get; }
    }
}
