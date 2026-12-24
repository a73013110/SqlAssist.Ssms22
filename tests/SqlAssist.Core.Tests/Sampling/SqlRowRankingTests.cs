using SqlAssist.Core.Sampling;
using Xunit;

namespace SqlAssist.Core.Tests.Sampling;

/// <summary>髒資料沉到後面，但一列都不少。</summary>
public sealed class SqlRowRankingTests
{
    [Theory]
    [InlineData("LN-0042", "a-9")]
    [InlineData("LN-17", "a-9")]
    [InlineData("N/A", "a/a")]
    [InlineData("王 小明", "w w")]
    [InlineData("2024-03-04 05:06:07", "9-9-9 9:9:9")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    public void 值的樣子不看長度(string? text, string expected) => Assert.Equal(expected, SqlValueShape.Of(text));

    [Fact]
    public void 一長串文字的樣子有上限() => Assert.Equal(24, SqlValueShape.Of("a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1").Length);

    [Fact]
    public void 少見與空的排在後面()
    {
        string?[][] rows =
        {
            new[] { "TEST", null, "x" },
            new[] { "LN-1", "2024-01-01", "備註一" },
            new[] { "LN-22", "2024-01-02", null },
            new[] { "LN-333", "????", "1" },
            new[] { "LN-4", "2024-01-04", "memo" },
        };

        var order = SqlRowRanking.Rank(rows.Length, 3, (row, column) => rows[row][column]);

        // 1 與 4 每一格都像這張表；0 是測試資料，幾乎全空。
        Assert.Equal(new[] { 4, 1, 2, 3, 0 }, order);
    }

    [Fact]
    public void 同分照原本的順序() =>
        Assert.Equal(new[] { 0, 1, 2 }, SqlRowRanking.Rank(3, 1, (row, _) => "LN-" + row));

    [Fact]
    public void 沒有資料列時是空的() => Assert.Empty(SqlRowRanking.Rank(0, 3, (_, _) => ""));
}
