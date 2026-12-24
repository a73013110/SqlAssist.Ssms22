using System;
using System.Data;
using SqlAssist.Core.Sampling;

namespace SqlAssist.Metadata.Sampling;

/// <summary>一張資料表大概多大；來自目錄檢視，不讀資料。</summary>
internal readonly struct SqlRowSampleSize
{
    public SqlRowSampleSize(long rows, long pages)
    {
        Rows = rows;
        Pages = pages;
    }

    public long Rows { get; }

    /// <summary>抽頁會抽到的那些頁；長文字另外存放的頁不算。</summary>
    public long Pages { get; }

    /// <summary>問不出來時為 null：沒有權限看配置單位時，頁數是 NULL。</summary>
    internal static SqlRowSampleSize? Read(IDataRecord record) =>
        record.IsDBNull(0) || record.IsDBNull(1) ? null : new SqlRowSampleSize(record.GetInt64(0), record.GetInt64(1));
}

/// <summary>
/// 這一次怎麼讀：讀整張還是只抽一部分的頁、抽到的列要不要再隨機篩掉一些。
/// </summary>
/// <remarks>
/// 上限用「頁」不用「列」：一張表一頁放七百列還是三列差兩百倍，而伺服器付的代價是頁。
/// 只取前幾列是最便宜的，卻也最不準——資料表最前面往往是上線前的測試資料。
/// </remarks>
internal readonly struct SqlRowSamplePlan
{
    /// <summary>最多給幾列。</summary>
    public const int RowLimit = 200;

    /// <summary>沒有條件時讀的頁數；兩百頁約 1.6 MB，在忙碌的正式機上也看不出來。</summary>
    private const long SamplePages = 200;

    /// <summary>有條件時讀的頁數；要的是符合的列，抽太少會找不到明明存在的值。</summary>
    private const long SearchPages = 2000;

    /// <summary>隨機篩選後預計剩下的列數；比上限多一點，篩完才不會常常不滿。</summary>
    private const long TargetRows = 260;

    private SqlRowSamplePlan(SqlRowSampleScope scope, double? percent = null, long? keepOutOf = null)
    {
        Scope = scope;
        Percent = percent;
        KeepOutOf = keepOutOf;
    }

    public SqlRowSampleScope Scope { get; }

    /// <summary>抽百分之幾的頁；null 代表整張讀。</summary>
    public double? Percent { get; }

    /// <summary>平均每這麼多列留下 <see cref="TargetRows"/> 列；null 代表全留。</summary>
    public long? KeepOutOf { get; }

    /// <summary>每這麼多列留幾列；與 <see cref="KeepOutOf"/> 一起用。</summary>
    public static long KeepCount => TargetRows;

    /// <summary>直接從頭取；抽頁一列都沒抽到、或不知道有多大時用。</summary>
    public static SqlRowSamplePlan First => new(SqlRowSampleScope.First);

    public static SqlRowSamplePlan Create(
        SqlRowSampleSource source, SqlRowCondition condition, bool searchWhole, SqlRowSampleSize? size)
    {
        if (!condition.IsEmpty)
        {
            return size is not { } table || searchWhole || table.Pages <= SearchPages || source.CanSeek(condition)
                ? new SqlRowSamplePlan(SqlRowSampleScope.Whole)
                : new SqlRowSamplePlan(SqlRowSampleScope.Random, PercentOf(SearchPages, table.Pages));
        }

        if (size is not { } known) return First;
        if (known.Rows <= RowLimit) return new SqlRowSamplePlan(SqlRowSampleScope.Whole);

        var percent = known.Pages <= SamplePages ? (double?)null : PercentOf(SamplePages, known.Pages);
        var expected = (long)(known.Rows * (percent ?? 100) / 100);

        return new SqlRowSamplePlan(
            SqlRowSampleScope.Random, percent, expected > TargetRows ? expected : null);
    }

    private static double PercentOf(long pages, long total) => Math.Min(100, 100d * pages / total);
}
