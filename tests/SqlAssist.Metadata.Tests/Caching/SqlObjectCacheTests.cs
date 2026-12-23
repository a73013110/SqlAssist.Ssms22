using SqlAssist.Metadata.Caching;
using Xunit;

namespace SqlAssist.Metadata.Tests.Caching;

public sealed class SqlObjectCacheTests
{
    [Fact]
    public void 清除之後才回來的舊查詢不寫回快取()
    {
        var cache = new SqlObjectCache<string>(capacity: 4);
        var version = cache.Version;

        cache.Clear();

        Assert.Equal("舊的", cache.Store(1, "舊的", version));
        Assert.Null(cache.Find(1));

        cache.Store(1, "新的", cache.Version);
        Assert.Equal("新的", cache.Find(1));
    }

    [Fact]
    public void 丟掉單一物件不影響其他物件()
    {
        var cache = new SqlObjectCache<string>(capacity: 4);
        cache.Store(1, "Loan", cache.Version);
        cache.Store(2, "Lib_Reader", cache.Version);
        var version = cache.Version;

        cache.Remove(1);
        cache.Store(1, "舊的 Loan", version);

        Assert.Null(cache.Find(1));
        Assert.Equal("Lib_Reader", cache.Find(2));
    }

    [Fact]
    public void 滿了整批清掉_更新既有的不算()
    {
        var cache = new SqlObjectCache<string>(capacity: 2);
        cache.Store(1, "a", cache.Version);
        cache.Store(2, "b", cache.Version);

        cache.Store(2, "b2", cache.Version);
        Assert.Equal("a", cache.Find(1));

        cache.Store(3, "c", cache.Version);
        Assert.Null(cache.Find(1));
        Assert.Equal("c", cache.Find(3));
    }
}
