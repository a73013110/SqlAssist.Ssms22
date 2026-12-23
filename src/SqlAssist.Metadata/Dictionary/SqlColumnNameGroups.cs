using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlAssist.Metadata.Dictionary;

/// <summary>
/// 同名資料行的比較：同一個名字在幾張表上、型別與說明一不一致、空著的那幾格該寫什麼。
/// </summary>
/// <remarks>
/// 「同名」不分大小寫：<c>ReaderNo</c> 與 <c>READERNO</c> 在同一個資料庫裡幾乎一定是同一個意思，
/// 而預設定序本來就不分。
///
/// 說明的建議只在「有寫的那幾張都寫成同一句」時給：多數決會把一個寫錯的說明複製到更多張表上，
/// 而建議的意義是「照抄已經一致的那一句」，不是猜。
/// </remarks>
public sealed class SqlColumnNameGroup
{
    internal SqlColumnNameGroup(string name, int count, IReadOnlyList<string> types, IReadOnlyList<string> descriptions, int missing)
    {
        Name = name;
        Count = count;
        Types = types;
        Descriptions = descriptions;
        MissingDescriptions = missing;
    }

    /// <summary>第一次見到的寫法。</summary>
    public string Name { get; }

    /// <summary>有幾個資料行叫這個名字（每張表或檢視一個）。</summary>
    public int Count { get; }

    /// <summary>出現過的型別，出現次數多的在前。</summary>
    public IReadOnlyList<string> Types { get; }

    /// <summary>寫過的說明（不含空白），出現次數多的在前。</summary>
    public IReadOnlyList<string> Descriptions { get; }

    /// <summary>沒有說明的有幾個。</summary>
    public int MissingDescriptions { get; }

    public bool HasMixedTypes => Types.Count > 1;

    public bool HasMixedDescriptions => Descriptions.Count > 1;

    /// <summary>不只一個，而且型別或說明不一樣；「只看不一致」照這一條。</summary>
    public bool IsInconsistent => Count > 1 && (HasMixedTypes || HasMixedDescriptions);

    /// <summary>空著的那幾格可以照抄的說明；寫過的不只一種、或一個都沒寫時為 null。</summary>
    public string? Suggestion => Descriptions.Count == 1 && MissingDescriptions > 0 ? Descriptions[0] : null;
}

/// <summary>
/// 一份資料字典裡每一個資料行名稱的比較結果；問到哪一個名稱才算哪一個，算過的留著。
/// </summary>
/// <remarks>
/// 說明改了只作廢那一個名稱（<see cref="Invalidate"/>）。每改一格就整份重算的那一版，六萬個資料行的
/// 資料庫每按一次 Enter 都要在 UI 執行緒上花一百多毫秒，而畫面上看得到的同名格子不過幾十個。
///
/// 給 UI 執行緒用，不能同時在多個執行緒上問。
/// </remarks>
public sealed class SqlColumnNameGroups
{
    private readonly Func<SqlDescriptionTarget, string, string> _currentDescription;
    private readonly Dictionary<string, List<(SqlDictionaryObject Owner, SqlDictionaryColumn Column)>> _members =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SqlColumnNameGroup> _groups = new(StringComparer.OrdinalIgnoreCase);

    private SqlColumnNameGroups(Func<SqlDescriptionTarget, string, string> currentDescription) =>
        _currentDescription = currentDescription;

    public static SqlColumnNameGroups Empty { get; } = new((_, original) => original);

    /// <summary>
    /// 照名稱分組；比較用的說明在問的那一刻才取。
    /// </summary>
    /// <param name="currentDescription">
    /// 目前的說明（含還沒寫回的編輯）：使用者剛在一張表上補了說明，其他同名的那幾格就該立刻看得到
    /// 建議，而那一句還沒寫回資料庫。
    /// </param>
    public static SqlColumnNameGroups Build(SqlDataDictionary dictionary, Func<SqlDescriptionTarget, string, string> currentDescription)
    {
        if (dictionary is null) throw new ArgumentNullException(nameof(dictionary));
        if (currentDescription is null) throw new ArgumentNullException(nameof(currentDescription));

        var groups = new SqlColumnNameGroups(currentDescription);

        foreach (var item in dictionary.Objects)
        {
            foreach (var column in item.Columns)
            {
                if (!groups._members.TryGetValue(column.Name, out var members))
                {
                    groups._members[column.Name] = members = new List<(SqlDictionaryObject, SqlDictionaryColumn)>(1);
                }

                members.Add((item, column));
            }
        }

        return groups;
    }

    /// <summary>這個名稱的比較結果；字典裡沒有這個名稱時為 null。</summary>
    public SqlColumnNameGroup? Find(string columnName)
    {
        if (columnName is null || !_members.TryGetValue(columnName, out var members)) return null;
        if (!_groups.TryGetValue(columnName, out var group)) _groups[columnName] = group = Compare(members);
        return group;
    }

    /// <summary>叫這個名稱的某一個資料行換了說明；下一次問的時候重算。</summary>
    public void Invalidate(string columnName) => _groups.Remove(columnName ?? throw new ArgumentNullException(nameof(columnName)));

    private SqlColumnNameGroup Compare(List<(SqlDictionaryObject Owner, SqlDictionaryColumn Column)> members)
    {
        var types = new List<string>(members.Count);
        var descriptions = new List<string>();

        foreach (var (owner, column) in members)
        {
            types.Add(column.DataType);
            var description = SqlDescriptionValue.Normalize(_currentDescription(owner.TargetOf(column), column.Description));
            if (description.Length > 0) descriptions.Add(description);
        }

        return new SqlColumnNameGroup(
            members[0].Column.Name,
            members.Count,
            Ranked(types, StringComparer.OrdinalIgnoreCase),
            Ranked(descriptions, StringComparer.Ordinal),
            members.Count - descriptions.Count);
    }

    /// <summary>不重複的值，出現次數多的在前；同次數時照第一次出現的順序，畫面上的先後才不會每次重算都跳。</summary>
    private static IReadOnlyList<string> Ranked(List<string> values, StringComparer comparer) =>
        values.Count < 2 ? values : values.GroupBy(value => value, comparer).OrderByDescending(same => same.Count()).Select(same => same.Key).ToList();
}
