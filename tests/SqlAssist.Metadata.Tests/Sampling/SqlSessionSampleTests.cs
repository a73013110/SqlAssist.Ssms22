using System.Data;
using System.Linq;
using SqlAssist.Core.Sampling;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Sampling;
using Xunit;

namespace SqlAssist.Metadata.Tests.Sampling;

/// <summary>借查詢視窗自己的連線讀暫存資料表：讀得到，而且不動到使用者的任何東西。</summary>
public sealed class SqlSessionSampleTests
{
    /// <summary><c>SELECT … INTO</c> 寫在指令碼裡的沒有型別；讀的時候照連線上實際的樣子。</summary>
    [Fact]
    public void 欄位照連線上實際的樣子_不照指令碼()
    {
        var connection = new FakeWindowConnection().Answer(new object?[] { 1, "R1" }, new object?[] { 2, null });

        var sample = Load(connection, Declared("Obsolete")).Sample!;

        Assert.Equal(new[] { "LoanNo", "ReaderNo" }, sample.Columns.Select(column => column.Name));
        Assert.Equal(new[] { "int", "varchar(10)" }, sample.Columns.Select(column => column.Column.DataType));
        Assert.Equal(1, sample.Request.Source.KeyColumnCount);
        Assert.Equal(SqlRowSampleScope.Whole, sample.Scope);
        Assert.Contains("FROM [#Loan]", connection.Commands[1].CommandText);
    }

    /// <summary>
    /// 每一條命令都帶參數、都從同一段設定開始，連線也不關。
    /// </summary>
    /// <remarks>沒有參數的命令是一般批次，裡面的 <c>SET</c> 會留在使用者的連線上。</remarks>
    [Fact]
    public void 用完不留下任何設定()
    {
        var connection = new FakeWindowConnection().Answer(new object?[] { 1, "R1" });

        Load(connection, Declared());

        Assert.Equal(2, connection.Commands.Count);
        Assert.All(connection.Commands, command =>
        {
            Assert.NotEmpty(command.Parameters);
            Assert.StartsWith("SET STATISTICS XML OFF;", command.CommandText);
            Assert.Contains("SET XACT_ABORT OFF; SET IMPLICIT_TRANSACTIONS OFF;", command.CommandText);
            Assert.Contains("SET TEXTSIZE -1; SET LOCK_TIMEOUT 1000; SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;", command.CommandText);
            Assert.Equal(SqlRowSampleLoader.SessionTimeoutSeconds, command.CommandTimeout);
        });
        Assert.False(connection.IsDisposed);
        Assert.Equal("Library", connection.Database);
    }

    /// <summary>目錄在 tempdb，名稱走參數。</summary>
    [Fact]
    public void 向tempdb問這張表()
    {
        var connection = new FakeWindowConnection();

        Load(connection, Structure("#Lo]an'"));

        var command = connection.Commands[0];
        Assert.Equal("tempdb..[#Lo]]an']", ((IDbDataParameter)command.Parameters["@name"]!).Value);
        Assert.DoesNotContain("#Lo", command.CommandText);
        Assert.Contains("[tempdb].sys.columns", command.CommandText);
        Assert.DoesNotMatch(@"(?<!\[tempdb\]\.)\bsys\.", command.CommandText);
    }

    [Fact]
    public void 大的暫存資料表也只抽一部分的頁()
    {
        var connection = new FakeWindowConnection { Size = (10_000_000, 400_000) }.Answer(new object?[] { 1, "R1" });

        Load(connection, Declared());

        Assert.Contains("[#Loan] TABLESAMPLE SYSTEM (0.05 PERCENT)", connection.Commands[1].CommandText);
    }

    [Fact]
    public void 還沒建立時說出是哪一張()
    {
        var result = Load(new FakeWindowConnection { Columns = null }, Declared());

        Assert.Equal(SqlRowSampleFailureKind.Unavailable, result.Failure);
        Assert.Equal(RowSampleText.TableNotFound("#Loan"), result.Message);
    }

    /// <summary>只產生執行計畫的視窗一列都不回；說成「還沒建立」會讓人白跑一次。</summary>
    [Fact]
    public void 視窗設成不執行時說明原因()
    {
        var connection = new FakeWindowConnection { Executes = false };

        var result = Load(connection, Declared());

        Assert.Equal(SqlRowSampleFailureKind.Unavailable, result.Failure);
        Assert.Equal(RowSampleText.NotExecuting, result.Message);
        Assert.Single(connection.Commands);
    }

    /// <summary>
    /// 運算式出錯時 SQL Server 會回復整個交易；計算資料行光是選取就會算，與條件同一種風險。
    /// </summary>
    /// <remarks>其餘的查詢是我們自己組的，照樣可以看。</remarks>
    [Theory]
    [InlineData("ReaderNo = 1", null)]
    [InlineData("", "ReaderNo")]
    public void 有交易時不執行使用者寫的運算式(string condition, string? computed)
    {
        var refused = new FakeWindowConnection { OpenTransactions = 1, ComputedColumn = computed };
        var result = Load(refused, Declared(), condition);

        Assert.Equal(SqlRowSampleFailureKind.ExpressionRefused, result.Failure);
        Assert.Equal(RowSampleText.OpenTransaction, result.Message);
        Assert.Single(refused.Commands);

        var idle = new FakeWindowConnection { ComputedColumn = computed }.Answer(new object?[] { 1, "R1" });
        Assert.NotNull(Load(idle, Declared(), condition).Sample);

        var allowed = new FakeWindowConnection { OpenTransactions = 1 }.Answer(new object?[] { 1, "R1" });
        Assert.NotNull(Load(allowed, Declared()).Sample);
    }

    /// <summary>指令碼改過、重新執行之後欄位可能不同；一樣時畫面才留得住欄寬與排序。</summary>
    [Fact]
    public void 分得出欄位有沒有變()
    {
        var connection = new FakeWindowConnection();
        var first = Load(connection, Declared()).Sample!.Request.Source;
        var again = Load(new FakeWindowConnection(), Declared()).Sample!.Request.Source;
        var changed = Load(new FakeWindowConnection { Columns = new[] { ("LoanNo", "bigint"), ("ReaderNo", "varchar") } }, Declared())
            .Sample!.Request.Source;

        Assert.True(again.HasSameShape(first));
        Assert.False(changed.HasSameShape(first));
        Assert.False(first.HasSameShape(null));
    }

    private static SqlRowSampleResult Load(FakeWindowConnection connection, SqlObjectStructure structure, string condition = "") =>
        SqlRowSampleLoader.LoadFromSession(connection, new SqlRowSampleRequest(
            new SqlRowSampleSource(structure), SqlRowCondition.TryParse(condition, out _, inQueryWindow: true)!));

    private static SqlObjectStructure Declared(params string[] columns) => Structure("#Loan", columns);

    private static SqlObjectStructure Structure(string name, params string[] columns) =>
        new(new SqlObjectDetail(
            new SqlObjectInfo(0, "", name, SqlObjectKind.TemporaryTable),
            columns.Select((column, index) => new SqlColumnInfo(index + 1, column, "", isNullable: true)).ToArray()));
}
