using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlAssist.Core.Sampling;

/// <summary>
/// 一批資料列的閱讀順序：最像這張表平常樣子的在前，髒資料沉到後面。
/// </summary>
/// <remarks>
/// 只排順序，一列都不藏：哪一列算髒是猜的，藏起來的那一刻使用者看到的就不是這張表了。
///
/// 規則只有一條：每一格的分數是「這一欄有值的列裡，有多少和它同一個樣子」，空的不給分，整列加總。
/// 空的多、樣子少見的列自然在後面，不必為測試資料、缺漏、格式錯各寫一條；備註那種每列都不同的欄，
/// 每一列拿到的分數都一樣少，不影響結果。
/// </remarks>
public static class SqlRowRanking
{
    /// <summary>回傳列的索引，照閱讀順序；同分照原本的順序。</summary>
    /// <param name="text">第幾列、第幾欄的文字；空的回 null 或空白。</param>
    public static int[] Rank(int rowCount, int columnCount, Func<int, int, string?> text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));

        var scores = new double[rowCount];
        var shapes = new string[rowCount];

        for (var column = 0; column < columnCount; column++)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var filled = 0;

            for (var row = 0; row < rowCount; row++)
            {
                var shape = shapes[row] = SqlValueShape.Of(text(row, column));
                if (shape.Length == 0) continue;

                filled++;
                counts[shape] = counts.TryGetValue(shape, out var count) ? count + 1 : 1;
            }

            for (var row = 0; row < rowCount; row++)
            {
                if (shapes[row].Length != 0) scores[row] += (double)counts[shapes[row]] / filled;
            }
        }

        return Enumerable.Range(0, rowCount).OrderByDescending(row => scores[row]).ToArray();
    }
}
