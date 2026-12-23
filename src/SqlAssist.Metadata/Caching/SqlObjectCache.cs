using System.Collections.Generic;

namespace SqlAssist.Metadata.Caching;

/// <summary>以 <c>object_id</c> 為鍵、有上限的物件快取；第二層與第四層各一份。</summary>
/// <remarks>
/// 超過上限時整批清掉，換取實作簡單與可預期的記憶體用量。
///
/// 清除期間仍在飛的查詢不得把舊內容寫回來：<c>ALTER TABLE</c> 之後按重新整理，
/// 剛好還沒回來的那一次查詢會讓畫面停在舊的欄位，而再按一次之前看不出來。
/// 所以載入前先取 <see cref="Version"/>，寫入時對不上就不收。
/// </remarks>
internal sealed class SqlObjectCache<T>
    where T : class
{
    private readonly object _lock = new();
    private readonly Dictionary<int, T> _items = new();
    private readonly int _capacity;
    private int _version;

    public SqlObjectCache(int capacity)
    {
        _capacity = capacity;
    }

    /// <summary>目前的版次；載入前取，交回給 <see cref="Store"/>。</summary>
    public int Version
    {
        get
        {
            lock (_lock)
            {
                return _version;
            }
        }
    }

    public T? Find(int objectId)
    {
        lock (_lock)
        {
            return _items.TryGetValue(objectId, out var item) ? item : null;
        }
    }

    /// <summary>記下載入的結果並原樣傳回；<paramref name="version"/> 之後清除過就只傳回、不記。</summary>
    public T Store(int objectId, T item, int version)
    {
        lock (_lock)
        {
            if (version == _version)
            {
                if (_items.Count >= _capacity && !_items.ContainsKey(objectId))
                {
                    _items.Clear();
                }

                _items[objectId] = item;
            }
        }

        return item;
    }

    /// <summary>丟掉一個物件；其他物件正在飛的查詢這一次也不收，只是下一次要再查。</summary>
    public void Remove(int objectId)
    {
        lock (_lock)
        {
            _version++;
            _items.Remove(objectId);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _version++;
            _items.Clear();
        }
    }
}
