using System;
using SqlAssist.Metadata.Caching;
using SqlAssist.Metadata.Model;
using Xunit;

namespace SqlAssist.Metadata.Tests.Caching;

public sealed class SqlObjectCacheTests
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(5);

    [Fact]
    public void 清除之後才回來的舊查詢不寫回快取()
    {
        var cache = Create();
        var ticket = cache.Begin();

        cache.Clear();
        cache.Store(Detail(1, "舊的"), ticket);
        Assert.Null(cache.Find(1));

        cache.Store(Detail(1, "新的"), cache.Begin());
        Assert.Equal("新的", cache.Find(1)!.Detail.Definition);
    }

    /// <summary>比的是出發的先後：慢的那一次讀到的是修改之前的內容。</summary>
    [Fact]
    public void 先出發卻晚回來的不蓋掉後出發的()
    {
        var cache = Create();
        var slow = cache.Begin();
        var quick = cache.Begin();

        cache.Store(Detail(1, "新的"), quick);
        cache.Store(Detail(1, "舊的"), slow);

        Assert.Equal("新的", cache.Find(1)!.Detail.Definition);
    }

    [Fact]
    public void 丟掉單一物件不影響其他物件()
    {
        var cache = Create();
        cache.Store(Detail(1), cache.Begin());
        cache.Store(Detail(2), cache.Begin());
        var ticket = cache.Begin();

        cache.Remove(1);
        cache.Store(Detail(1), ticket);

        Assert.Null(cache.Find(1));
        Assert.NotNull(cache.Find(2));
    }

    [Fact]
    public void 滿了整批清掉_更新既有的不算()
    {
        var cache = Create(capacity: 2);
        cache.Store(Detail(1), cache.Begin());
        cache.Store(Detail(2), cache.Begin());

        cache.Store(Detail(2), cache.Begin());
        Assert.NotNull(cache.Find(1));

        cache.Store(Detail(3), cache.Begin());
        Assert.Null(cache.Find(1));
        Assert.NotNull(cache.Find(3));
    }

    [Fact]
    public void 明細換新之後舊結構跟著消失_也接不回來()
    {
        var cache = Create();
        var first = Detail(1);
        cache.Store(first, cache.Begin());
        cache.Attach(new SqlObjectStructure(first));
        Assert.NotNull(cache.Find(1)!.Structure);

        cache.Store(Detail(1), cache.Begin());
        Assert.Null(cache.Find(1)!.Structure);

        cache.Attach(new SqlObjectStructure(first));
        Assert.Null(cache.Find(1)!.Structure);
    }

    [Fact]
    public void 新鮮的不必補_過期的同時只讓一個去補()
    {
        var fresh = Create();
        fresh.Store(Detail(1), fresh.Begin());
        Assert.False(fresh.TryClaim(1));

        var expired = Create(lifetime: TimeSpan.Zero);
        expired.Store(Detail(1), expired.Begin());
        Assert.True(expired.TryClaim(1));
        Assert.False(expired.TryClaim(1));

        // 補回來之後又過期，才輪到下一次。
        expired.Store(Detail(1), expired.Begin());
        Assert.True(expired.TryClaim(1));
    }

    private static SqlObjectCache Create(int capacity = 4, TimeSpan? lifetime = null) =>
        new(capacity, lifetime ?? Long, retryAfter: Long);

    private static SqlObjectDetail Detail(int objectId, string? definition = null) => new(
        new SqlObjectInfo(objectId, "dbo", "usp_Renew", SqlObjectKind.Procedure),
        Array.Empty<SqlColumnInfo>(), Array.Empty<SqlParameterInfo>(), definition);
}
