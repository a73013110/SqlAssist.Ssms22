using System;
using System.Collections.Generic;

namespace SqlAssist.Core.Parsing;

/// <summary>指令碼自己宣告的一個名稱：CTE、暫存資料表或資料表變數。</summary>
public interface ISqlScriptDeclaration
{
    string Name { get; }

    /// <summary>宣告在原始文字裡的起點。</summary>
    int Start { get; }
}

/// <summary>
/// 指令碼宣告過的一種名稱；同一個名稱可以宣告好幾次。
/// </summary>
/// <remarks>
/// 一份指令碼裡重複取名是常態：每一句各寫自己的 <c>WITH cte AS (…)</c>、每個程序各宣告一次
/// <c>@rows</c>、<c>DROP TABLE #tmp</c> 之後換一種資料行重建。只留一份的話，其餘每一處列出的都是別人的欄位，
/// 而畫面上看不出是錯的。
///
/// 要找哪一份只有一條規則：引用的位置之前<b>最近</b>的那一份；前面都沒有時才是後面的第一份
/// （使用者先寫了引用再回頭補宣告）。批次與語句的界線不另外判：下一段重用同一個名稱時一定自己先宣告，
/// 最近的那一份就是它。
/// </remarks>
public sealed class SqlScriptRoster<T> where T : class, ISqlScriptDeclaration
{
    /// <summary>一個都沒宣告；這條路徑在每一次按鍵上，而那是絕大多數指令碼的情形。</summary>
    public static readonly SqlScriptRoster<T> Empty = new(new Dictionary<string, List<T>>());

    private readonly Dictionary<string, List<T>> _declarations;

    private SqlScriptRoster(Dictionary<string, List<T>> declarations) => _declarations = declarations;

    /// <summary>宣告過的名稱，各出現一次。</summary>
    public IReadOnlyCollection<string> Names => _declarations.Keys;

    public bool Contains(string name) => _declarations.ContainsKey(name);

    /// <summary>從 <paramref name="position"/> 引用 <paramref name="name"/> 時指的那一份；沒有宣告過時是 null。</summary>
    /// <param name="position">引用所在的字元位置。</param>
    public T? Find(string name, int position)
    {
        if (!_declarations.TryGetValue(name, out var declarations))
        {
            return null;
        }

        var nearest = declarations[0];

        foreach (var declaration in declarations)
        {
            if (IsNearer(declaration, nearest, position))
            {
                nearest = declaration;
            }
        }

        return nearest;
    }

    /// <summary>兩份宣告之中，<paramref name="candidate"/> 才是 <paramref name="position"/> 引用得到的那一份。</summary>
    internal static bool IsNearer(ISqlScriptDeclaration candidate, ISqlScriptDeclaration current, int position)
    {
        var candidateBefore = candidate.Start <= position;

        return candidateBefore != current.Start <= position
            ? candidateBefore
            : candidateBefore ? candidate.Start > current.Start : candidate.Start < current.Start;
    }

    /// <summary>邊掃邊收；一個都沒收到時交出共用的空名冊，不配置任何東西。</summary>
    internal struct Builder
    {
        private Dictionary<string, List<T>>? _declarations;

        public void Add(T declaration)
        {
            _declarations ??= new Dictionary<string, List<T>>(StringComparer.OrdinalIgnoreCase);

            if (!_declarations.TryGetValue(declaration.Name, out var declarations))
            {
                _declarations.Add(declaration.Name, declarations = new List<T>(1));
            }

            declarations.Add(declaration);
        }

        public readonly SqlScriptRoster<T> Build() => _declarations is null ? Empty : new SqlScriptRoster<T>(_declarations);
    }
}
