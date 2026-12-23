using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SqlAssist.KeywordGenerator;

/// <summary>
/// 片語表 SqlClausePhrases.Generated.txt 的寫出；由 Core 的 <c>SqlClausePhraseTable</c> 讀，兩邊要一起改。
/// </summary>
/// <remarks>一行一個片語，重跑之後的差異一眼看得出是哪一格多了或少了字。</remarks>
internal static class PhraseTableFormat
{
    public static string Write(CatalogData data)
    {
        var builder = new StringBuilder();

        void Line(string text)
        {
            builder.Append(text).Append('\n');
        }

        Line("# 由 tools/Generate-Keywords.ps1 產生，請勿手動編輯。");
        Line($"# 來源：Microsoft.SqlServer.TransactSql.ScriptDom {data.ScriptDomVersion}（{data.ParserName}）");
        Line("#");
        Line("# 一行一個片語，以 Tab 分隔：尾巴、前一格的位置、探測文字、接得上的字（以 | 分隔）、旗標。");
        Line("# 旗標：C 封閉、V 收變數、N 名稱格、E 語句到那裡已經完整、A 附加片語（比對永遠是「可能」，只把字加進那一格）、- 都不是。");
        Line("# 探測文字執行期用不到，輸出來是為了讓測試逐條回驗：片語比對對那段文字必須認出同一個片語，兩邊說的才是同一個位置。");

        foreach (var phrase in data.Phrases)
        {
            Line(Row(phrase.Pattern, phrase.After, phrase.Probe, phrase.Words, Flags(phrase)));
        }

        // 只認位置的附加片語尾巴是空的：把關鍵字目錄給不了的片語開頭加進那個位置。
        foreach (var additive in data.Additive)
        {
            Line(Row(string.Empty, [additive.After], additive.Probe, additive.Words, "A"));
        }

        foreach (var phrase in data.TailAdditive)
        {
            Line(Row(phrase.Pattern, phrase.After, phrase.Probe, phrase.Words, "A"));
        }

        return builder.ToString();
    }

    private static string Flags(ProbedPhrase phrase)
    {
        var flags = (phrase.Closed ? "C" : "") + (phrase.TakesVariable ? "V" : "") + (phrase.TakesName ? "N" : "") + (phrase.EndsStatement ? "E" : "");
        return flags.Length == 0 ? "-" : flags;
    }

    private static string Row(string pattern, IReadOnlyCollection<string> after, string probe, IReadOnlyCollection<string> words, string flags)
    {
        string[] fields = [pattern, after.Count == 0 ? "None" : string.Join(", ", after), probe, string.Join("|", words), flags];

        if (fields.Any(field => field.IndexOfAny(['\t', '\r', '\n']) >= 0) || words.Any(word => word.Contains('|')) || pattern.StartsWith("#", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"片語「{pattern}」含有片語表的分隔字元，寫不進一行：{string.Join(" / ", fields)}");
        }

        return string.Join("\t", fields);
    }
}
