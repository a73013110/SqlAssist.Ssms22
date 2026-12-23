using System;
using System.Collections.Generic;
using System.IO;

namespace SqlAssist.Core.Keywords;

/// <summary>
/// 讀出產生的片語表 <c>SqlClausePhrases.Generated.txt</c>，一行一個片語。
/// </summary>
/// <remarks>
/// 片語表不寫成 C# 的陣列初始化：幾千個片語展開成一個兩萬行的靜態建構式，JIT 編譯它要四百毫秒，
/// 全落在開啟 SSMS 之後第一次建議清單上。格式由產生器的 <c>PhraseTableFormat</c> 寫出，兩邊要一起改。
/// </remarks>
internal static class SqlClausePhraseTable
{
    private const string ResourceName = "SqlAssist.Core.Keywords.SqlClausePhrases.Generated.txt";

    private const int FieldCount = 5;

    internal static SqlClausePhrase[] Load()
    {
        using var stream = typeof(SqlClausePhraseTable).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Resource '{ResourceName}' is missing.");
        using var reader = new StreamReader(stream);
        return Read(reader);
    }

    internal static SqlClausePhrase[] Read(TextReader reader)
    {
        var phrases = new List<SqlClausePhrase>();

        // 位置與接得上的字大量重複（ON／OFF 就有幾百格），同樣的內容共用一份。
        var positions = new Dictionary<string, SqlKeywordPosition>(StringComparer.Ordinal);
        var wordLists = new Dictionary<string, string[]>(StringComparer.Ordinal);

        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var fields = line.Split('\t');

            if (fields.Length != FieldCount)
            {
                throw new FormatException($"Phrase table row '{line}' must have {FieldCount} fields.");
            }

            if (!positions.TryGetValue(fields[1], out var after))
            {
                after = (SqlKeywordPosition)Enum.Parse(typeof(SqlKeywordPosition), fields[1]);
                positions.Add(fields[1], after);
            }

            if (!wordLists.TryGetValue(fields[3], out var words))
            {
                words = fields[3].Length == 0 ? Array.Empty<string>() : fields[3].Split('|');
                wordLists.Add(fields[3], words);
            }

            bool closed = false, variable = false, name = false, ends = false, additive = false;

            foreach (var flag in fields[4])
            {
                switch (flag)
                {
                    case 'C': closed = true; break;
                    case 'V': variable = true; break;
                    case 'N': name = true; break;
                    case 'E': ends = true; break;
                    case 'A': additive = true; break;
                    case '-': break;
                    default: throw new FormatException($"Phrase table row '{line}' has an unknown flag '{flag}'.");
                }
            }

            phrases.Add(new SqlClausePhrase(
                fields[0], after, fields[2], closed, ends, words, isAdditive: additive, takesVariable: variable, takesName: name));
        }

        return phrases.ToArray();
    }
}
