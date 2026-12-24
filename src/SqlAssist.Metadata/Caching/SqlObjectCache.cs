using System;
using System.Collections.Generic;
using SqlAssist.Metadata.Model;

namespace SqlAssist.Metadata.Caching;

/// <summary>以 <c>object_id</c> 為鍵、有上限與有效期的物件快取；一個物件的第二、三、四層是同一筆。</summary>
/// <remarks>
/// 放在同一筆，明細換新時依舊明細組出來的結構就跟著消失。各存一份的症狀是展開 <c>ALTER</c> 剛讀到
/// 新定義，預覽卻還畫著舊的那一份。
///
/// 超過上限時整批清掉，換取實作簡單與可預期的記憶體用量。
///
/// 先出發的查詢不得蓋掉後出發的結果，清除之前出發的也不得把舊內容寫回來：<c>ALTER TABLE</c> 之後按
/// 重新整理，剛好還沒回來的那一次會讓畫面停在舊的欄位。所以載入前先取 <see cref="Begin"/>，
/// 寫入時比的是出發的先後，不是回來的先後。
/// </remarks>
internal sealed class SqlObjectCache
{
    private readonly object _lock = new();
    private readonly Dictionary<int, Entry> _items = new();

    /// <summary>已經有人去背景補的物件，與出發的時刻。</summary>
    private readonly Dictionary<int, DateTimeOffset> _claims = new();

    private readonly int _capacity;
    private readonly TimeSpan _lifetime;
    private readonly TimeSpan _retryAfter;
    private long _sequence;

    /// <summary>最後一次清除時的序號；不大於它的查詢都是清除之前出發的。</summary>
    private long _clearedAt;

    /// <param name="lifetime">一筆載入多久之後算過期。</param>
    /// <param name="retryAfter">背景補過一次之後，隔多久才准再補；失敗的也算。</param>
    public SqlObjectCache(int capacity, TimeSpan lifetime, TimeSpan retryAfter)
    {
        _capacity = capacity;
        _lifetime = lifetime;
        _retryAfter = retryAfter;
    }

    /// <summary>登記一次即將出發的查詢；交回給 <see cref="Store"/>。</summary>
    public Ticket Begin()
    {
        lock (_lock)
        {
            return new Ticket(++_sequence, DateTimeOffset.UtcNow);
        }
    }

    public Entry? Find(int objectId)
    {
        lock (_lock)
        {
            return _items.TryGetValue(objectId, out var item) ? item : null;
        }
    }

    public bool IsFresh(Entry entry) => DateTimeOffset.UtcNow - entry.LoadedAt < _lifetime;

    /// <summary>記下載入的明細；出發之後清除過，或已經有更晚出發的結果時不收。</summary>
    public void Store(SqlObjectDetail detail, Ticket ticket)
    {
        var objectId = detail.Object.ObjectId;

        lock (_lock)
        {
            _claims.Remove(objectId);

            if (ticket.Sequence <= _clearedAt)
            {
                return;
            }

            if (_items.TryGetValue(objectId, out var existing))
            {
                if (existing.Ticket.Sequence > ticket.Sequence)
                {
                    return;
                }
            }
            else if (_items.Count >= _capacity)
            {
                _items.Clear();
            }

            _items[objectId] = new Entry(detail, structure: null, ticket);
        }
    }

    /// <summary>把結構接到它所依據的那一份明細上；那一份已經不在了就不收。</summary>
    public void Attach(SqlObjectStructure structure)
    {
        var objectId = structure.Detail.Object.ObjectId;

        lock (_lock)
        {
            if (_items.TryGetValue(objectId, out var existing) && ReferenceEquals(existing.Detail, structure.Detail))
            {
                _items[objectId] = new Entry(existing.Detail, structure, existing.Ticket);
            }
        }
    }

    /// <summary>這個物件該不該去背景補；回答 true 就是由呼叫端去補。</summary>
    /// <remarks>
    /// 在途與剛失敗過是同一個答案：滑鼠在同一個字上晃動、每一次按鍵都會問，而連不上的目標每一次都要
    /// 等滿逾時。
    /// </remarks>
    public bool TryClaim(int objectId)
    {
        lock (_lock)
        {
            if (_items.TryGetValue(objectId, out var item) && IsFresh(item))
            {
                return false;
            }

            var now = DateTimeOffset.UtcNow;

            if (_claims.TryGetValue(objectId, out var claimedAt) && now - claimedAt < _retryAfter)
            {
                return false;
            }

            _claims[objectId] = now;
            return true;
        }
    }

    /// <summary>丟掉一個物件；其他物件正在飛的查詢這一次也不收，只是下一次要再查。</summary>
    public void Remove(int objectId)
    {
        lock (_lock)
        {
            _clearedAt = _sequence;
            _items.Remove(objectId);
            _claims.Remove(objectId);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _clearedAt = _sequence;
            _items.Clear();
            _claims.Clear();
        }
    }

    /// <summary>一次查詢出發的先後與時刻。</summary>
    internal readonly struct Ticket
    {
        public Ticket(long sequence, DateTimeOffset startedAt)
        {
            Sequence = sequence;
            StartedAt = startedAt;
        }

        public long Sequence { get; }

        public DateTimeOffset StartedAt { get; }
    }

    /// <summary>一個物件此刻記著的內容；不可變，讀到的明細與結構一定是同一版。</summary>
    internal sealed class Entry
    {
        public Entry(SqlObjectDetail detail, SqlObjectStructure? structure, Ticket ticket)
        {
            Detail = detail;
            Structure = structure;
            Ticket = ticket;
        }

        public SqlObjectDetail Detail { get; }

        /// <summary>還沒有人要過第四層時為 null。</summary>
        public SqlObjectStructure? Structure { get; }

        public Ticket Ticket { get; }

        /// <summary>
        /// 查詢<b>出發</b>的時刻，不是回來的時刻：等待期間資料庫上的修改不在這一份裡。
        /// </summary>
        public DateTimeOffset LoadedAt => Ticket.StartedAt;
    }
}
