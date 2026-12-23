using System.Linq;
using SqlAssist.Core.Parsing;
using Xunit;

namespace SqlAssist.Core.Tests.Parsing;

public sealed class SqlScriptTokensTests
{
    /// <summary>從整份詞元取出來的前段，要與只看得到前文時切出來的一模一樣；差一個詞元，位置分析就換一個答案。</summary>
    [Theory]
    [InlineData("SELECT l.LoanNo FROM dbo.Loan l WHERE l.Fee <= 1.5e-3 AND l.Note <> N'逾期''s'")]
    [InlineData("SELECT [Lo]]an], \"Copy\" FROM [dbo].[Loan] -- 註解 '\r\nWHERE a::b != @@ROWCOUNT")]
    [InlineData("/* 開頭 */ DECLARE @r TABLE (a int);\nGO\n--尾端\n/* 沒關")]
    [InlineData("MERGE t USING s ON t.a = s.a WHEN MATCHED THEN UPDATE SET a += $action, b = $12.5, c = 0x1F")]
    [InlineData("SELECT 'a--b', a--b\n, a/**/b, a - -b, a / *b")]
    [InlineData("")]
    public void BeforeMatchesTokenizingTheTextBefore(string sql)
    {
        var script = new SqlScriptTokens(sql);

        for (var end = 0; end <= sql.Length; end++)
        {
            Assert.Equal(
                SqlTokenizer.Tokenize(sql.Substring(0, end)).Select(Describe),
                script.Before(end).Select(Describe));
        }
    }

    [Fact]
    public void BeforeDoesNotExposeTokensPastTheEnd()
    {
        var before = new SqlScriptTokens("SELECT LoanNo FROM Loan").Before(14);

        Assert.Equal(2, before.Count);
        Assert.Throws<System.ArgumentOutOfRangeException>(() => before[2]);
    }

    private static (SqlTokenKind, int, int, string, string, bool) Describe(SqlToken token) =>
        (token.Kind, token.Start, token.Length, token.Text, token.Value, token.IsQuoted);
}
