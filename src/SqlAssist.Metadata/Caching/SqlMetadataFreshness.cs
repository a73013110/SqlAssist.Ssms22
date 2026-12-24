using System;

namespace SqlAssist.Metadata.Caching;

/// <summary>
/// 一次讀取能接受多舊的快取。
/// </summary>
/// <remarks>
/// 一條規則分兩邊：給人看的（建議清單、滑鼠停留、預覽）用 <see cref="Cached"/>，會被執行的
/// （展開進編輯器、F12 開出來的定義）用 <see cref="Current"/>。後者拿到舊的，症狀是使用者在上一版
/// 上面改、按下 F5 就把別人的修改蓋掉，而畫面上看不出那一份是舊的。
///
/// 每一個讀取端都要明說，沒有預設值：忘了寫的那一個會安靜地拿到快取。
/// </remarks>
public readonly struct SqlMetadataFreshness
{
    private readonly DateTimeOffset _after;

    private SqlMetadataFreshness(DateTimeOffset after)
    {
        _after = after;
    }

    /// <summary>快取裡有就用；過期怎麼補由 <see cref="SqlMetadataCatalog"/> 決定。</summary>
    public static SqlMetadataFreshness Cached => default;

    /// <summary>一定重新問資料庫；問不到就是沒有，不拿舊的頂替。</summary>
    public static SqlMetadataFreshness Current => Since(DateTimeOffset.UtcNow);

    /// <summary>這一刻之後才開始載入的才算；使用者按了重新整理，之後的每一次讀取都帶著那一刻。</summary>
    public static SqlMetadataFreshness Since(DateTimeOffset moment) => new(moment);

    internal bool Accepts(DateTimeOffset loadedAt) => loadedAt > _after;
}
