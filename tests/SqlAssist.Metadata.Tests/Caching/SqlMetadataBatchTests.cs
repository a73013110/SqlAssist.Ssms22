using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SqlAssist.Core.Notifications;
using SqlAssist.Metadata.Caching;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Querying;
using Xunit;

namespace SqlAssist.Metadata.Tests.Caching;

/// <summary>
/// 一個物件的細節與結構各自一趟往返問完，而且每一份結果都對得回自己那一條查詢。
/// </summary>
public sealed class SqlMetadataBatchTests
{
    [Fact]
    public async Task 程序的細節一趟問完()
    {
        var source = new BatchSource
        {
            [SqlMetadataQueries.ObjectDescription] = Rows(new object?[] { "續借" }),
            [SqlMetadataQueries.Parameters] = Rows(new object?[] { 1, "@LoanId", "int", (short)4, (byte)10, (byte)0, false }),
            [SqlMetadataQueries.Definition] = Rows(new object?[] { "P", "CREATE PROCEDURE dbo.usp_Renew AS RETURN;" })
        };

        var detail = await Create(source).GetDetailAsync(
            new SqlObjectInfo(7, "dbo", "usp_Renew", SqlObjectKind.Procedure), SqlMetadataFreshness.Cached, CancellationToken.None, NotificationOrigin.User);

        Assert.NotNull(detail);
        Assert.Equal("續借", detail.Description);
        Assert.Equal("@LoanId", Assert.Single(detail.Parameters).Name);
        Assert.StartsWith("CREATE PROCEDURE", detail.Definition);
        Assert.Single(source.Commands);
        Assert.Equal(7, source.Commands[0].ObjectId);
    }

    [Fact]
    public async Task 同義字的定義跟著細節一起回來()
    {
        var source = new BatchSource { [SqlMetadataQueries.SynonymBase] = Rows(new object?[] { "[LibArchive].[dbo].[Loan]" }) };

        var detail = await Create(source).GetDetailAsync(
            new SqlObjectInfo(8, "dbo", "syn_Loan", SqlObjectKind.Synonym), SqlMetadataFreshness.Cached, CancellationToken.None, NotificationOrigin.User);

        Assert.Contains("[LibArchive].[dbo].[Loan]", detail!.Definition);
        Assert.Single(source.Commands);
    }

    [Fact]
    public async Task 資料表的結構一趟問完()
    {
        var source = new BatchSource
        {
            [SqlMetadataQueries.ForeignKeys] = Rows(
                new object?[] { "FK_Loan_Reader", "dbo", "Lib_Reader", "ReaderId", "Id", "NO_ACTION", "CASCADE" }),
            [SqlMetadataQueries.CheckConstraints] = Rows(new object?[] { "CK_Loan_Days", "([Days]>(0))", false, false, false, null }),
            [SqlMetadataQueries.TableStorage] = Rows(new object?[] { "PRIMARY", "FG", null, true, null, true }),
            [SqlMetadataQueries.Triggers] = Rows(new object?[] { "tr_Loan", "CREATE TRIGGER tr_Loan ON dbo.Loan AFTER INSERT AS RETURN;", false, "TR" })
        };

        var structure = await Create(source).GetStructureAsync(
            new SqlObjectInfo(9, "dbo", "Loan", SqlObjectKind.Table), SqlMetadataFreshness.Cached, CancellationToken.None, NotificationOrigin.User);

        Assert.Equal("FK_Loan_Reader", Assert.Single(structure!.ForeignKeys).Name);
        Assert.Equal("CK_Loan_Days", Assert.Single(structure.CheckConstraints).Name);
        Assert.Equal("PRIMARY", structure.Storage.DataSpace?.Name);
        Assert.Equal("tr_Loan", Assert.Single(structure.Triggers).Name);

        // 第二層一趟、第四層一趟。
        Assert.Equal(2, source.Commands.Count);
    }

    /// <summary>OPENQUERY 一次只收一條，物件識別碼也得各自內嵌。</summary>
    [Fact]
    public async Task 連結伺服器上每一條各自改寫()
    {
        var source = new BatchSource();
        var catalog = new SqlMetadataCatalog(
            source, TimeSpan.FromMinutes(5), qualifier: SqlCatalogQualifier.ForLinkedServer("LibMirror", "Library"));

        await catalog.GetDetailAsync(
            new SqlObjectInfo(7, "dbo", "usp_Renew", SqlObjectKind.Procedure), SqlMetadataFreshness.Cached, CancellationToken.None, NotificationOrigin.User);

        // 只看明細那一趟：改寫過的查詢對不上這裡的答案，物件因此查無此物，後面接著重讀清單。
        var command = source.Commands[0];
        Assert.Equal(3, command.Text.Split("OPENQUERY(").Length - 1);
        Assert.DoesNotContain(SqlMetadataQueries.ObjectIdParameterName, command.Text);
        Assert.Null(command.ObjectId);
    }

    /// <summary>少一份結果代表後面都對錯位置；那是程式錯誤，不可安靜讀下去。</summary>
    [Fact]
    public void 結果集不夠時擲例外()
    {
        var batch = new SqlMetadataBatch();
        batch.Add("SELECT 1;", record => record.GetInt32(0));
        batch.Add("SELECT 2;", record => record.GetInt32(0));

        using var table = Rows(new object?[] { 1 });
        Assert.Throws<InvalidOperationException>(() => batch.Read(table.CreateDataReader(), CancellationToken.None));
    }

    private static SqlMetadataCatalog Create(BatchSource source) => new(source, TimeSpan.FromMinutes(5));

    private static DataTable Rows(object?[] row)
    {
        var table = new DataTable();

        for (var index = 0; index < row.Length; index++)
        {
            table.Columns.Add("c" + index, row[index]?.GetType() ?? typeof(string));
        }

        table.Rows.Add(row);
        return table;
    }

    /// <summary>照命令文字裡每一條查詢出現的順序回結果集；沒有指定內容的回空的一份。</summary>
    private sealed class BatchSource : ISqlConnectionSource, IEnumerable
    {
        // 物件存在而沒有說明；一列都不回的話，目錄會當成編號換過而重讀物件清單。
        private readonly Dictionary<string, DataTable> _answers = new()
        {
            [SqlMetadataQueries.ObjectDescription] = Rows(new object?[] { null })
        };

        public List<(string Text, int? ObjectId)> Commands { get; } = new();

        public string CacheKey => "library-server|Library";

        public string ServerCacheKey => "library-server";

        public string DatabaseName => "Library";

        public DataTable this[string query]
        {
            set => _answers[query] = value;
        }

        public IDbConnection OpenConnection() => new BatchConnection(this);

        public IEnumerator GetEnumerator() => _answers.GetEnumerator();

        public IDataReader Read(string text, int? objectId)
        {
            Commands.Add((text, objectId));

            // 每一條查詢只有一個最外層的結尾分號，以它切開。
            var tables = text.Split(new[] { ";\n", ";" }, StringSplitOptions.RemoveEmptyEntries)
                .Where(part => part.Trim().Length > 0)
                .Select(part => _answers.FirstOrDefault(pair => pair.Key.Trim().TrimEnd(';') == part.Trim()).Value ?? Empty())
                .ToArray();

            return new DataTableReader(tables);
        }

        private static DataTable Empty()
        {
            var table = new DataTable();
            table.Columns.Add("none", typeof(string));
            return table;
        }
    }

    private sealed class BatchConnection(BatchSource source) : FakeDbConnection
    {
        public override IDbCommand CreateCommand() => new BatchCommand(source);
    }

    private sealed class BatchCommand(BatchSource source) : FakeDbCommand
    {
        private readonly FakeParameterCollection _parameters = new();

        public override IDataParameterCollection Parameters => _parameters;

        public override IDbDataParameter CreateParameter() => new FakeParameter();

        public override IDataReader ExecuteReader() => source.Read(
            CommandText,
            _parameters.Count == 0 ? null : (int)((FakeParameter)_parameters[0]!).Value!);
    }
}
