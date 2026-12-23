using SqlAssist.Core.Completion;
using SqlAssist.Metadata.Completion;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Querying;
using SqlAssist.Metadata.Tests.Querying;
using Xunit;

namespace SqlAssist.Metadata.Tests.Completion;

public sealed class SqlCatalogSuggestionsTests
{
    /// <summary>
    /// 同義字有自己的種類：<c>DROP SYNONYM</c> 只列它們，<c>FROM</c> 之後照樣與資料表同格。
    /// </summary>
    [Fact]
    public void 同義字是自己的種類()
    {
        var suggestion = Assert.Single(SqlCatalogSuggestions.Objects(new[]
        {
            new SqlObjectInfo(1, "dbo", "syn_Loan", SqlObjectKind.Synonym)
        }));

        Assert.Equal(SuggestionKind.Synonym, suggestion.Kind);
        Assert.Equal("dbo", suggestion.SchemaName);
    }

    /// <summary>
    /// 純量函式也能 <c>EXEC</c>；它的傳回值讀進來時已經換成說明字，不可當成參數名稱列出來。
    /// </summary>
    [Fact]
    public void 純量函式的傳回值不是參數建議()
    {
        var function = new SqlObjectInfo(1, "dbo", "fn_DueDate", SqlObjectKind.ScalarFunction);
        var suggestion = Assert.Single(SqlCatalogSuggestions.Parameters(function, new SqlObjectDetail(function, parameters: new[]
        {
            SqlMetadataReader.ReadParameter(new FakeDataRecord(0, "", "date", (short)3, (byte)10, (byte)0, true)),
            SqlMetadataReader.ReadParameter(new FakeDataRecord(1, "@LoanId", "int", (short)4, (byte)10, (byte)0, false))
        })));

        Assert.Equal("@LoanId = ", suggestion.InsertionText);
    }
}
