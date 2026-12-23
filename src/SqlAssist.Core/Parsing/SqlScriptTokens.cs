using System;
using System.Collections;
using System.Collections.Generic;

namespace SqlAssist.Core.Parsing;

/// <summary>
/// 一份指令碼的詞元，切一次；游標前那一段從同一份取。
/// </summary>
/// <remarks>
/// 補全每按一鍵都要兩份：位置分析只看游標前，範圍分析要看整份。各切各的話同一段前文掃兩次，
/// 而且幾千行的詞元陣列會進大型物件堆積，一鍵多配置一份就早一點逼出完整回收。
/// 整份延後到第一次要的時候才切：游標在字串或註解裡時根本用不到。
/// </remarks>
internal sealed class SqlScriptTokens
{
    private IReadOnlyList<SqlToken>? all;

    public SqlScriptTokens(string text)
    {
        Text = text ?? throw new ArgumentNullException(nameof(text));
    }

    public string Text { get; }

    public IReadOnlyList<SqlToken> All => all ??= SqlTokenizer.Tokenize(Text);

    /// <summary>
    /// 只看得到 <paramref name="end"/> 之前的文字時會切出的詞元，與切 <c>Text.Substring(0, end)</c> 相同。
    /// </summary>
    /// <remarks>
    /// 最後一個完整詞元之後那一小段重切：<paramref name="end"/> 可能落在詞元中間（<c>&lt;|=</c>、<c>[Lo|an]</c>），
    /// 也可能切開註解的開頭（<c>-|-</c>），整份詞元裡看不出前半段是什麼。
    /// </remarks>
    public IReadOnlyList<SqlToken> Before(int end)
    {
        var tokens = All;
        var count = CountEndingBy(tokens, end);

        if (count == tokens.Count && end == Text.Length)
        {
            return tokens;
        }

        var tail = SqlTokenizer.Tokenize(Text, count == 0 ? 0 : tokens[count - 1].End, end);
        var before = new Prefix(tokens, count);

        if (tail.Count == 0)
        {
            return before;
        }

        var joined = new List<SqlToken>(count + tail.Count);
        joined.AddRange(before);
        joined.AddRange(tail);
        return joined;
    }

    private static int CountEndingBy(IReadOnlyList<SqlToken> tokens, int end)
    {
        var low = 0;
        var high = tokens.Count;

        while (low < high)
        {
            var middle = low + (high - low) / 2;

            if (tokens[middle].End <= end)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>前 <see cref="Count"/> 個詞元，不複製。</summary>
    private sealed class Prefix : IReadOnlyList<SqlToken>
    {
        private readonly IReadOnlyList<SqlToken> tokens;

        public Prefix(IReadOnlyList<SqlToken> tokens, int count)
        {
            this.tokens = tokens;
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
}
