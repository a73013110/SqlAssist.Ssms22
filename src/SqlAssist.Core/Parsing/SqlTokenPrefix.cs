using System;
using System.Collections;
using System.Collections.Generic;

namespace SqlAssist.Core.Parsing;

/// <summary>前 <see cref="Count"/> 個詞元，不複製。</summary>
/// <remarks>
/// 「只看到這裡為止」是分析的常見問法，而它在每一次按鍵上：幾千行的指令碼一份詞元陣列就有兩 MB，
/// 複製出來的那一份直接進大型物件堆積。
/// </remarks>
internal sealed class SqlTokenPrefix : IReadOnlyList<SqlToken>
{
    private readonly IReadOnlyList<SqlToken> tokens;

    public SqlTokenPrefix(IReadOnlyList<SqlToken> tokens, int count)
    {
        this.tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        if (count < 0 || count > tokens.Count) throw new ArgumentOutOfRangeException(nameof(count));
        Count = count;
    }

    public int Count { get; }

    public SqlToken this[int index] =>
        index < Count ? tokens[index] : throw new ArgumentOutOfRangeException(nameof(index));

    public IEnumerator<SqlToken> GetEnumerator()
    {
        for (var index = 0; index < Count; index++)
        {
            yield return tokens[index];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
