using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlAssist.Core.Snippets;

/// <summary>
/// 一整份「這一輪生效」的 Snippet 清單。
/// </summary>
/// <remarks>
/// 不可變而且<b>唯讀</b>：異動一律走
/// <see cref="SqlSnippetMerger"/>（內建值＋使用者紀錄合併出新的一份）。
/// 這裡刻意不提供 Set／Remove，因為以捷徑為鍵的異動在有了穩定 ID 之後語意是壞的
/// ——換掉一筆同捷徑但不同 ID 的片段，會安靜地把對方的 ID 也一起換掉。
///
/// 讀取端（建議清單、展開器）拿到的永遠是一致的一份，而且是穩定的參考：
/// <c>SqlAsyncCompletionSource</c> 靠比對參考決定要不要重建整批候選項。
/// </remarks>
public sealed class SqlSnippetLibrary
{
    /// <summary>檔案格式版本；欄位語意有不相容變動時才加。</summary>
    public const int CurrentVersion = 2;
    private readonly Dictionary<string, SqlSnippet> _byId;

    public SqlSnippetLibrary(IReadOnlyList<SqlSnippet> snippets)
    {
        Snippets = snippets ?? Array.Empty<SqlSnippet>();
        _byId = new Dictionary<string, SqlSnippet>(StringComparer.OrdinalIgnoreCase);

        foreach (var snippet in Snippets)
        {
            if (!string.IsNullOrWhiteSpace(snippet.Id) && !_byId.ContainsKey(snippet.Id))
            {
                _byId[snippet.Id] = snippet;
            }
        }
    }

    public static SqlSnippetLibrary Empty { get; } = new(Array.Empty<SqlSnippet>());

    public IReadOnlyList<SqlSnippet> Snippets { get; }

    public int Count => Snippets.Count;

    public bool TryGetById(string id, out SqlSnippet snippet)
    {
        if (string.IsNullOrEmpty(id))
        {
            snippet = null!;
            return false;
        }

        return _byId.TryGetValue(id, out snippet!);
    }
}
