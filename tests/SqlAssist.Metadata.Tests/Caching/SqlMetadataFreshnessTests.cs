using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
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
/// 改過的程序，下一次讀到的是哪一版。
/// </summary>
public sealed class SqlMetadataFreshnessTests
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task 有效期內給人看的用快取_要執行的一定重讀()
    {
        var server = new ProcedureServer { Body = "舊版" };
        var catalog = new SqlMetadataCatalog(server, Long);
        Assert.Equal("舊版", (await Read(catalog, server.Current, SqlMetadataFreshness.Cached))!.Definition);

        server.Body = "新版";

        Assert.Equal("舊版", (await Read(catalog, server.Current, SqlMetadataFreshness.Cached))!.Definition);
        Assert.Equal("新版", (await Read(catalog, server.Current, SqlMetadataFreshness.Current))!.Definition);

        // 重讀的那一份也換掉快取，接著看的人不會又看到舊的。
        Assert.Equal("新版", (await Read(catalog, server.Current, SqlMetadataFreshness.Cached))!.Definition);
    }

    [Fact]
    public async Task 讀不到時不拿舊的頂替_快取仍留給看的人()
    {
        var server = new ProcedureServer { Body = "舊版" };
        var catalog = new SqlMetadataCatalog(server, Long);
        await Read(catalog, server.Current, SqlMetadataFreshness.Cached);

        server.IsDown = true;

        Assert.Null(await Read(catalog, server.Current, SqlMetadataFreshness.Current));
        Assert.Equal("舊版", (await Read(catalog, server.Current, SqlMetadataFreshness.Cached))!.Definition);
    }

    [Fact]
    public async Task 過期的先給舊的並在背景換新()
    {
        var server = new ProcedureServer { Body = "舊版" };
        var catalog = new SqlMetadataCatalog(server, TimeSpan.Zero);
        await Read(catalog, server.Current, SqlMetadataFreshness.Cached);
        server.Body = "新版";

        Assert.Equal("舊版", (await Read(catalog, server.Current, SqlMetadataFreshness.Cached))!.Definition);

        // 背景那一次沒有把手可等；期限只用來偵測卡死。
        Assert.True(SpinWait.SpinUntil(
            () => catalog.FindCachedDetail(server.Current.ObjectId)?.Definition == "新版", TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task 連不上時過期的不會每次都重撞()
    {
        var server = new ProcedureServer { Body = "舊版" };
        var catalog = new SqlMetadataCatalog(server, TimeSpan.Zero, failureBackoff: Long);
        await Read(catalog, server.Current, SqlMetadataFreshness.Cached);
        server.IsDown = true;
        var before = server.Attempts;

        await catalog.WarmDetailAsync(server.Current);
        await catalog.WarmDetailAsync(server.Current);
        Assert.Equal("舊版", (await Read(catalog, server.Current, SqlMetadataFreshness.Cached))!.Definition);

        Assert.Equal(before + 1, server.Attempts);
    }

    /// <summary>名稱沒變而 object_id 換了；照舊編號問只會得到一個沒有內容的程序。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 卸除重建之後照名稱找到新的那一個(bool rebuiltTwice)
    {
        var server = new ProcedureServer { Body = "舊版" };
        var catalog = new SqlMetadataCatalog(server, Long);
        var listed = Assert.Single((await catalog.GetSnapshotAsync(CancellationToken.None)).Objects);
        await Read(catalog, listed, SqlMetadataFreshness.Cached);

        if (rebuiltTwice)
        {
            // 清單停在第二代，手上拿的是第一代。
            server.Recreate("中間版");
            await Read(catalog, listed, SqlMetadataFreshness.Current);
        }

        server.Recreate("新版");
        var detail = await Read(catalog, listed, SqlMetadataFreshness.Current);

        Assert.Equal("新版", detail!.Definition);
        Assert.Equal(server.Current.ObjectId, detail.Object.ObjectId);
        Assert.Equal(server.Current.ObjectId, Assert.Single(catalog.CachedSnapshot.Objects).ObjectId);
        Assert.Null(catalog.FindCachedDetail(listed.ObjectId));
    }

    [Fact]
    public async Task 真的卸除了就是沒有_不給空的明細也不留舊的()
    {
        var server = new ProcedureServer { Body = "舊版" };
        var catalog = new SqlMetadataCatalog(server, Long);
        var listed = Assert.Single((await catalog.GetSnapshotAsync(CancellationToken.None)).Objects);

        await Read(catalog, listed, SqlMetadataFreshness.Cached);
        server.Drop();

        Assert.Null(await Read(catalog, listed, SqlMetadataFreshness.Current));
        Assert.Null(catalog.FindCachedDetail(listed.ObjectId));
        Assert.Empty(catalog.CachedSnapshot.Objects);
    }

    /// <summary>剛建好的不在快取的清單裡；使用者按下展開的那一次不該先要他去按重新整理。</summary>
    [Fact]
    public async Task 要執行的查不到名稱時重讀清單_給人看的不重讀()
    {
        var server = new ProcedureServer { Body = "舊版" };
        var catalog = new SqlMetadataCatalog(server, Long);
        await catalog.GetSnapshotAsync(CancellationToken.None);
        server.Name = "usp_Checkout";
        var attempts = server.Attempts;

        Assert.Empty(await Find(SqlMetadataFreshness.Cached));
        Assert.Equal(attempts, server.Attempts);

        Assert.Single(await Find(SqlMetadataFreshness.Current));
        Assert.Equal(attempts + 1, server.Attempts);

        // 找得到的不必為了名稱再問一次。
        Assert.Single(await Find(SqlMetadataFreshness.Current));
        Assert.Equal(attempts + 1, server.Attempts);

        Task<IReadOnlyList<SqlObjectInfo>> Find(SqlMetadataFreshness freshness) =>
            catalog.FindObjectsAsync("usp_Checkout", "dbo", freshness, CancellationToken.None);
    }

    [Fact]
    public async Task 展開讀到新定義之後預覽不再給舊結構()
    {
        var server = new ProcedureServer { Body = "舊版" };
        var catalog = new SqlMetadataCatalog(server, Long);
        await catalog.GetStructureAsync(
            server.Current, SqlMetadataFreshness.Cached, CancellationToken.None, NotificationOrigin.User);
        Assert.Equal("舊版", catalog.FindCachedStructure(server.Current.ObjectId)!.Definition);

        server.Body = "新版";
        await Read(catalog, server.Current, SqlMetadataFreshness.Current);

        Assert.Null(catalog.FindCachedStructure(server.Current.ObjectId));
        var structure = await catalog.GetStructureAsync(
            server.Current, SqlMetadataFreshness.Cached, CancellationToken.None, NotificationOrigin.User);
        Assert.Equal("新版", structure!.Definition);
    }

    [Fact]
    public async Task 過期的結構直接重讀()
    {
        var server = new ProcedureServer { Body = "舊版" };
        var catalog = new SqlMetadataCatalog(server, TimeSpan.Zero);
        await catalog.GetStructureAsync(
            server.Current, SqlMetadataFreshness.Cached, CancellationToken.None, NotificationOrigin.User);
        server.Body = "新版";

        Assert.Null(catalog.FindCachedStructure(server.Current.ObjectId));
        var structure = await catalog.GetStructureAsync(
            server.Current, SqlMetadataFreshness.Cached, CancellationToken.None, NotificationOrigin.User);
        Assert.Equal("新版", structure!.Definition);
    }

    [Fact]
    public async Task 重新整理之後第一次重讀_之後照用()
    {
        var server = new ProcedureServer { Body = "舊版" };
        var catalog = new SqlMetadataCatalog(server, Long);
        await Read(catalog, server.Current, SqlMetadataFreshness.Cached);
        server.Body = "新版";
        var refreshed = SqlMetadataFreshness.Current;

        // 同一個時鐘刻度內出發的分不出先後，寧可多查一次；等時鐘走一格才驗得到「照用」。
        var clicked = DateTimeOffset.UtcNow;
        SpinWait.SpinUntil(() => DateTimeOffset.UtcNow > clicked);

        Assert.Equal("新版", (await Read(catalog, server.Current, refreshed))!.Definition);
        var attempts = server.Attempts;
        await Read(catalog, server.Current, refreshed);
        Assert.Equal(attempts, server.Attempts);
    }

    private static Task<SqlObjectDetail?> Read(
        SqlMetadataCatalog catalog, SqlObjectInfo info, SqlMetadataFreshness freshness) =>
        catalog.GetDetailAsync(info, freshness, CancellationToken.None, NotificationOrigin.User);

    /// <summary>只有一支程序的資料庫；改本文、卸除、重建與斷線都由測試決定。</summary>
    private sealed class ProcedureServer : ISqlConnectionSource
    {
        private int _attempts;
        private int _objectId = 7;
        private bool _exists = true;

        public string CacheKey => "library-server|Library";
        public string ServerCacheKey => "library-server";
        public string DatabaseName => "Library";
        public string Body { get; set; } = "";
        public string Name { get; set; } = "usp_Renew";
        public bool IsDown { get; set; }
        public int Attempts => Volatile.Read(ref _attempts);
        public SqlObjectInfo Current => new(_objectId, "dbo", Name, SqlObjectKind.Procedure);

        public void Drop() => _exists = false;

        public void Recreate(string body)
        {
            _objectId++;
            Body = body;
        }

        public IDbConnection OpenConnection()
        {
            Interlocked.Increment(ref _attempts);
            return IsDown ? throw new UnavailableException() : new Connection(this);
        }

        public IDataReader Read(string text, int? objectId) => new DataTableReader(text
            .Split([";\n", ";"], StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Trim())
            .Where(part => part.Length > 0)
            .Select(part => Answer(part, objectId))
            .ToArray());

        private DataTable Answer(string query, int? objectId)
        {
            bool Is(string known) => query == known.Trim().TrimEnd(';');
            var found = _exists && objectId == _objectId;

            if (Is(SqlMetadataQueries.Objects)) return Rows(_exists ? [_objectId, "dbo", Name, "P"] : null);
            if (Is(SqlMetadataQueries.ObjectDescription)) return Rows(found ? [DBNull.Value] : null);
            if (Is(SqlMetadataQueries.Definition)) return Rows(found ? ["P", Body] : null);
            return Rows(null);
        }

        private static DataTable Rows(object[]? row)
        {
            var table = new DataTable();
            foreach (var value in row ?? ["無"]) table.Columns.Add(null, value is DBNull ? typeof(string) : value.GetType());
            if (row is not null) table.Rows.Add(row);
            return table;
        }
    }

    private sealed class UnavailableException : DbException { }

    private sealed class Connection(ProcedureServer server) : FakeDbConnection
    {
        public override IDbCommand CreateCommand() => new Command(server);
    }

    private sealed class Command(ProcedureServer server) : FakeDbCommand
    {
        private readonly FakeParameterCollection _parameters = new();
        public override IDataParameterCollection Parameters => _parameters;
        public override IDbDataParameter CreateParameter() => new FakeParameter();
        public override IDataReader ExecuteReader() => server.Read(
            CommandText, _parameters.Count == 0 ? null : (int)((FakeParameter)_parameters[0]!).Value!);
    }
}
