using System;
using System.Collections.Generic;
using System.Threading;
using SqlAssist.Core.Search;
using SqlAssist.Metadata.Querying;

namespace SqlAssist.Metadata.Search;

/// <summary>
/// 以<b>伺服器</b>快取鍵存放的作業快照。
/// </summary>
/// <remarks>
/// 鍵走 <see cref="ISqlConnectionSource.ServerCacheKey"/> 而不是
/// <see cref="ISqlConnectionSource.CacheKey"/>，這是整個來源最容易寫錯的一行：
/// 後者含資料庫名稱，而作業與目前連在哪一個資料庫無關。用錯的症狀不是錯誤而是浪費
/// ——使用者在同一台伺服器上換一次資料庫，整批作業就重撈一次，而畫面上只看得出「搜尋變慢了」。
///
/// 份數上限而不是位元組上限，與 <see cref="SqlCatalogSearchIndexCache"/> 相反：
/// 那一邊一份索引的大小差到三個數量級（定義本文沒有上界），所以只能算位元組；
/// 這一邊單份的上限由 <see cref="SqlAgentJobSearchSnapshot.DefaultMaxCommandCharacters"/>
/// 擋住了，剩下要擋的只有「使用者在下拉裡換過幾台伺服器」。
///
/// <b>失敗不進快取。</b>否則權限恢復或連線回來之後仍然拿到「沒有資料」。
/// </remarks>
public sealed class SqlAgentJobSearchSnapshotCache
{
    /// <summary>同時留幾台伺服器的快照。</summary>
    public const int DefaultMaxEntries = 4;

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object> _buildGates = new(StringComparer.Ordinal);
    private long _clock;
    private int _loads;

    public SqlAgentJobSearchSnapshotCache(int maxEntries = DefaultMaxEntries)
    {
        if (maxEntries < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries));
        }

        MaxEntries = maxEntries;
    }

    public int MaxEntries { get; }

    /// <summary>向伺服器要過幾次快照。</summary>
    /// <remarks>
    /// 「有沒有重撈」靠這個數字，不靠結果筆數：命中快取與重新撈一次在結果上一模一樣。
    /// </remarks>
    public int Loads
    {
        get
        {
            lock (_gate) return _loads;
        }
    }

    /// <summary>已經有一份可以直接用的快照嗎。</summary>
    public bool IsFresh(string serverCacheKey)
    {
        if (serverCacheKey is null) throw new ArgumentNullException(nameof(serverCacheKey));

        lock (_gate) return _entries.ContainsKey(serverCacheKey);
    }

    /// <summary>
    /// 拿這台伺服器的快照，沒有就撈一份；資料庫說不行時回傳 null。
    /// </summary>
    /// <remarks>
    /// <b>鎖只鎖同一台伺服器。</b>整份快取一把鎖的症狀在這個來源上不明顯（一輪只問一台），
    /// 但把它與目錄那一份寫成不同的規矩，下一個人得先讀完兩份才知道哪一份是對的。
    /// 鎖的順序永遠是「先拿鍵鎖、再拿 <see cref="_gate"/>」，不會反過來——反過來的一條路徑
    /// 就是一個死結，而死結在搜尋上的症狀是工具窗整個不動，沒有任何訊息。
    ///
    /// 手上那一份沒有命令本文而這一輪要時，<b>整份重撈</b>：作業的資料量小，
    /// 兩條查詢比「只補第二段」那套合併邏輯便宜，也少一份會分岔的判斷。
    /// </remarks>
    /// <param name="unavailableKind">
    /// 回傳 null 時是哪一種讀不到；意義與
    /// <see cref="SqlAgentJobSearchSnapshot.TryLoad"/> 那一個相同。
    /// </param>
    public SqlAgentJobSearchSnapshot? GetOrLoad(
        ISqlConnectionSource connectionSource,
        bool includeCommands,
        CancellationToken cancellationToken,
        out SearchUnavailableKind unavailableKind)
    {
        unavailableKind = SearchUnavailableKind.Unknown;

        if (connectionSource is null)
        {
            throw new ArgumentNullException(nameof(connectionSource));
        }

        var key = connectionSource.ServerCacheKey;
        object gate;

        lock (_gate)
        {
            if (TryUse(key, includeCommands, out var ready)) return ready;
            gate = BuildGate(key);
        }

        lock (gate)
        {
            lock (_gate)
            {
                // 在鎖後面等的那段時間，先到的那一條可能已經撈好了。
                if (TryUse(key, includeCommands, out var ready)) return ready;
                _loads++;
            }

            return Store(key, SqlAgentJobSearchSnapshot.TryLoad(
                connectionSource, includeCommands, cancellationToken, out unavailableKind));
        }
    }

    /// <summary>
    /// 整批丟掉；使用者按重新整理，或換了一條連線。
    /// </summary>
    /// <remarks>
    /// 不像目錄那一邊分成「標記過期」與「整批丟掉」兩種：那一邊標記過期換到的是
    /// 沿著版本戳只重撈變更過的東西，而這一邊本來就整份重撈，兩條路的成本一樣。
    /// 多一種只是多一個要解釋的狀態。
    ///
    /// 建置鎖<b>不</b>跟著清掉：正在撈的那一條執行緒手上還握著它，換一顆新的等於同一台
    /// 伺服器可以被兩條執行緒同時撈。
    /// </remarks>
    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }

    /// <summary>呼叫端必須持有 <see cref="_gate"/>。</summary>
    private bool TryUse(string key, bool includeCommands, out SqlAgentJobSearchSnapshot? snapshot)
    {
        snapshot = null;

        if (!_entries.TryGetValue(key, out var cached)) return false;

        // 手上這一份沒有命令本文，而這一輪要：這不算命中。
        if (includeCommands && !cached.Snapshot.IncludesCommands) return false;

        cached.UsedAt = ++_clock;
        snapshot = cached.Snapshot;
        return true;
    }

    /// <summary>呼叫端必須持有 <see cref="_gate"/>。</summary>
    private object BuildGate(string key)
    {
        if (_buildGates.TryGetValue(key, out var gate)) return gate;

        gate = new object();
        _buildGates[key] = gate;
        return gate;
    }

    private SqlAgentJobSearchSnapshot? Store(string key, SqlAgentJobSearchSnapshot? snapshot)
    {
        if (snapshot is null) return null;

        lock (_gate)
        {
            _entries[key] = new Entry(snapshot, ++_clock);
            EvictExcess();
        }

        return snapshot;
    }

    /// <remarks>掃一遍找最舊的就夠：份數上限是個位數，而一輪搜尋最多跑一次。</remarks>
    private void EvictExcess()
    {
        while (_entries.Count > MaxEntries)
        {
            string? oldestKey = null;
            var oldestUsedAt = long.MaxValue;

            foreach (var pair in _entries)
            {
                if (pair.Value.UsedAt >= oldestUsedAt) continue;

                oldestUsedAt = pair.Value.UsedAt;
                oldestKey = pair.Key;
            }

            if (oldestKey is null) return;

            _entries.Remove(oldestKey);
        }
    }

    private sealed class Entry
    {
        internal Entry(SqlAgentJobSearchSnapshot snapshot, long usedAt)
        {
            Snapshot = snapshot;
            UsedAt = usedAt;
        }

        internal SqlAgentJobSearchSnapshot Snapshot { get; }

        /// <summary>最後一次被讀到是第幾號動作；淘汰時比這個。</summary>
        internal long UsedAt { get; set; }
    }
}
