using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlAssist.Core.Snippets;

/// <summary>片段搜尋：多詞跨捷徑、名稱與說明比對，不更動來源順序。</summary>
/// <remarks>包夾清單比對定案的片段，管理員比對編輯到一半的草稿，所以規則收的是三個欄位而不是片段。</remarks>
public sealed class SqlSnippetSearch
{
    private readonly string[] _terms;

    public SqlSnippetSearch(string? query) =>
        _terms = (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>沒有任何搜尋字；全部都算符合。</summary>
    public bool IsEmpty => _terms.Length == 0;

    public bool Matches(string shortcut, string title, string description) => _terms.All(term =>
        shortcut.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
        title.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
        description.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);

    public static IReadOnlyList<SqlSnippet> Filter(IReadOnlyList<SqlSnippet> snippets, string? query)
    {
        var search = new SqlSnippetSearch(query);

        return search.IsEmpty
            ? snippets
            : snippets.Where(snippet => search.Matches(snippet.Shortcut, snippet.Title, snippet.Description)).ToArray();
    }
}
