using System.Text.RegularExpressions;
using SqlAssist.Metadata.Querying;
using Xunit;

namespace SqlAssist.Metadata.Tests.Querying;

public sealed class SqlMetadataQueriesTests
{
    /// <summary>加了限定字的新欄位參考；<c>vec.</c> 與 <c>newer.</c> 是 APPLY 的結果，不算。</summary>
    private static readonly Regex QualifiedNewerColumn = new(
        @"\b(?!vec\.|newer\.)\w+\.(vector_|generated_always|is_hidden|is_sparse|is_column_set|is_masked|encryption_type" +
        @"|history_|is_memory_optimized|is_filetable|is_external|is_node|is_edge|ledger_)");

    /// <remarks>
    /// 這些欄位要較新的 SQL Server 才有（vector 是 2025），靠的是子查詢裡不加限定字的欄位找不到時
    /// 往外層的 NULL 綁。內層一寫成 <c>v.vector_dimensions</c>，舊版整份欄位查詢就是
    /// 語法錯誤，而降級會讓欄位建議、<c>SELECT *</c> 展開與結構預覽一起安靜地消失。
    /// </remarks>
    [Theory]
    [InlineData(nameof(SqlMetadataQueries.TableStorage), SqlMetadataQueries.TableStorage)]
    [InlineData(nameof(SqlMetadataQueries.Columns), SqlMetadataQueries.Columns)]
    [InlineData(nameof(SqlMetadataQueries.SystemColumns), SqlMetadataQueries.SystemColumns)]
    [InlineData(nameof(SqlMetadataQueries.Parameters), SqlMetadataQueries.Parameters)]
    [InlineData(nameof(SqlMetadataQueries.SystemParameters), SqlMetadataQueries.SystemParameters)]
    public void 較新版本才有的欄位只從退路讀(string name, string query)
    {
        Assert.Matches(@"AS no_(vector|newer_column|newer_table)\b", query);
        Assert.False(
            QualifiedNewerColumn.IsMatch(query),
            $"{name} 直接讀了較新版本才有的欄位：{QualifiedNewerColumn.Match(query).Value}");
    }
}
