using System;
using System.Collections.Generic;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Sampling;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 看過的樣本與打過的條件：回到同一張表時不必再查、也不必再打一次。
/// </summary>
/// <remarks>
/// 只留在記憶體裡，SSMS 關掉就沒了：條件與資料列都可能是別人的個人資料，不該落到磁碟上。
/// 只在 UI 執行緒上用。
/// </remarks>
internal sealed class SqlRowSampleHistory
{
    /// <summary>來回比對幾張表夠用；一份最多兩百列，每格最多兩百個字。</summary>
    private const int SampleLimit = 8;

    private const int ConditionLimit = 50;

    private readonly RecentItems<SqlObjectStructure, SqlRowSample> _samples = new(SampleLimit, ReferenceEquals);

    private readonly RecentItems<string, string> _conditions =
        new(ConditionLimit, (left, right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase));

    /// <summary>浮動預覽與工具視窗共用：移到工具視窗之後，條件與樣本還在。</summary>
    public static SqlRowSampleHistory Shared { get; } = new();

    /// <remarks>
    /// 認的是結構這個物件本身而不是名稱：換連線、換資料庫或重新整理之後都是另一份結構，
    /// 上一份的資料列就不會被當成這一份的。
    /// </remarks>
    public SqlRowSample? FindSample(SqlObjectStructure structure) => _samples.Find(structure);

    public void Remember(SqlObjectStructure structure, SqlRowSample sample) => _samples.Set(structure, sample);

    /// <summary>上次在這個名稱上打的條件；沒有時為空字串。</summary>
    /// <remarks>測試機與正式機上的同一張表共用一份：在兩邊看同一個條件正是常見的用法。</remarks>
    public string FindCondition(SqlObjectInfo target) => _conditions.Find(KeyOf(target)) ?? "";

    public void Remember(SqlObjectInfo target, string condition) => _conditions.Set(KeyOf(target), condition);

    private static string KeyOf(SqlObjectInfo target) => target.DatabaseName + "." + target.QualifiedName;

    /// <summary>最近用過的幾筆；數量少，線性找就好。</summary>
    private sealed class RecentItems<TKey, TValue> where TKey : class where TValue : class
    {
        private readonly List<(TKey Key, TValue Value)> _items = new();
        private readonly int _limit;
        private readonly Func<TKey, TKey, bool> _isSame;

        public RecentItems(int limit, Func<TKey, TKey, bool> isSame)
        {
            _limit = limit;
            _isSame = isSame;
        }

        public TValue? Find(TKey key)
        {
            var index = _items.FindIndex(item => _isSame(item.Key, key));
            if (index < 0) return null;

            var value = _items[index].Value;
            Set(key, value);
            return value;
        }

        public void Set(TKey key, TValue value)
        {
            _items.RemoveAll(item => _isSame(item.Key, key));
            if (_items.Count == _limit) _items.RemoveAt(0);
            _items.Add((key, value));
        }
    }
}
