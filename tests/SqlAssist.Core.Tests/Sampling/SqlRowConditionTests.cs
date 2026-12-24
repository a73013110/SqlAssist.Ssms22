using System.Linq;
using SqlAssist.Core.Localization;
using SqlAssist.Core.Sampling;
using Xunit;

namespace SqlAssist.Core.Tests.Sampling;

/// <summary>條件列收什麼、擋什麼，以及哪些條件有機會用到索引。</summary>
public sealed class SqlRowConditionTests
{
    [Theory]
    [InlineData("LoanNo = 1", "LoanNo = 1")]
    [InlineData("  where LoanNo = 1  ", "LoanNo = 1")]
    [InlineData("WHERE(LoanNo = 1)", "(LoanNo = 1)")]
    [InlineData("[Order] LIKE N'%a%' AND Due IS NULL", "[Order] LIKE N'%a%' AND Due IS NULL")]
    [InlineData("LoanNo = 1 -- 備註", "LoanNo = 1 -- 備註")]
    [InlineData("EXISTS (SELECT 1 FROM dbo.Copy AS c WHERE c.CopyNo = Loan.CopyNo)", "EXISTS (SELECT 1 FROM dbo.Copy AS c WHERE c.CopyNo = Loan.CopyNo)")]
    [InlineData("WhereFrom = 1", "WhereFrom = 1")]
    public void 收下一個條件(string text, string expected)
    {
        var condition = SqlRowCondition.TryParse(text, out var error);

        Assert.Equal("", error);
        Assert.Equal(expected, condition!.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void 空白是沒有條件(string text) => Assert.True(SqlRowCondition.TryParse(text, out _)!.IsEmpty);

    /// <summary>每一種都是「條件之外還夾帶了別的」。</summary>
    [Theory]
    [InlineData("1 = 1; DELETE dbo.Loan")]
    [InlineData("1 = 1) DELETE dbo.Loan --")]
    [InlineData("1 = 1 DELETE dbo.Loan")]
    [InlineData("1 = 1 ORDER BY LoanNo")]
    [InlineData("1 = 1 UNION SELECT 1")]
    [InlineData("1 = 1\r\nGO\r\nDROP TABLE dbo.Loan")]
    [InlineData("EXISTS (SELECT 1 FROM (DELETE dbo.Loan OUTPUT deleted.LoanNo) AS d)")]
    [InlineData("LoanNo =")]
    [InlineData("LoanNo")]
    [InlineData("SELECT * FROM dbo.Loan")]
    [InlineData("LoanNo = 1 /* 沒關上")]
    public void 擋下條件以外的東西(string text)
    {
        Assert.Null(SqlRowCondition.TryParse(text, out var error));
        Assert.NotEqual("", error);
    }

    /// <summary>剖析得過，但引數是在別處執行的另一段 SQL，或是這條連線看不到的東西。</summary>
    [Theory]
    [InlineData("LoanNo IN (SELECT a FROM OPENROWSET('MSOLEDBSQL', 'x', 'SELECT 1 AS a') AS r)")]
    [InlineData("LoanNo IN (SELECT a FROM OPENROWSET(BULK 'c:\\a.txt', SINGLE_CLOB) AS r)")]
    [InlineData("LoanNo IN (SELECT a FROM OPENQUERY(LIBSQL02, 'DELETE dbo.Loan') AS r)")]
    [InlineData("LoanNo IN (SELECT a FROM OPENDATASOURCE('MSOLEDBSQL', 'x').Library.dbo.Loan AS r)")]
    [InlineData("LoanNo = @loanNo")]
    [InlineData("LoanNo IN (SELECT LoanNo FROM #picked)")]
    public void 擋下別處執行與看不到的參考(string text)
    {
        Assert.Null(SqlRowCondition.TryParse(text, out var error));
        Assert.NotEqual("", error);
    }

    [Fact]
    public void 英文介面說得出是哪個名稱看不到()
    {
        using var language = SqlText.Use(SqlLanguage.Find("en")!);

        SqlRowCondition.TryParse("LoanNo IN (SELECT LoanNo FROM #picked)", out var error);

        Assert.Equal("The preview uses its own connection and can't see #picked from the query window.", error);
    }

    /// <summary>在查詢視窗自己的連線上看得到別的暫存資料表；變數在宣告它的那一批跑完時就沒了。</summary>
    [Fact]
    public void 在查詢視窗的連線上只放行暫存資料表()
    {
        Assert.NotNull(SqlRowCondition.TryParse("LoanNo IN (SELECT LoanNo FROM #picked)", out _, inQueryWindow: true));

        Assert.Null(SqlRowCondition.TryParse("LoanNo = @loanNo", out var error, inQueryWindow: true));
        Assert.Contains("@loanNo", error);
        Assert.Null(SqlRowCondition.TryParse("LoanNo IN (SELECT a FROM OPENQUERY(LIBSQL02, 'x') AS r)", out _, inQueryWindow: true));
    }

    [Theory]
    [InlineData("LoanNo = 1", "LoanNo")]
    [InlineData("1 = LoanNo", "LoanNo")]
    [InlineData("(Loan.[LoanNo] = 1 AND Due > GETDATE())", "Due,LoanNo")]
    [InlineData("LoanNo BETWEEN 1 AND 2", "LoanNo")]
    [InlineData("LoanNo IN (1, 2)", "LoanNo")]
    [InlineData("Title LIKE N'書%'", "Title")]
    [InlineData("Due IS NULL", "Due")]
    [InlineData("LoanNo = 1 OR LoanNo = 2", "LoanNo")]
    [InlineData("LoanNo = 1 OR Title = N'a'", "")]
    [InlineData("Title LIKE N'%書'", "")]
    [InlineData("LoanNo <> 1", "")]
    [InlineData("NOT LoanNo = 1", "")]
    [InlineData("LoanNo NOT IN (1, 2)", "")]
    [InlineData("ABS(LoanNo) = 1", "")]
    [InlineData("LoanNo = CopyNo", "")]
    [InlineData("LoanNo IN (SELECT LoanNo FROM dbo.Copy)", "")]
    public void 只有直接跟固定值比的欄位用得到索引(string text, string expected)
    {
        var condition = SqlRowCondition.TryParse(text, out _)!;

        Assert.Equal(expected, string.Join(",", condition.SeekColumns.OrderBy(name => name)));
    }

    [Theory]
    [InlineData("", "Due IS NULL", "Due IS NULL")]
    [InlineData("where LoanNo = 1", "Due IS NULL", "LoanNo = 1 AND Due IS NULL")]
    [InlineData("LoanNo = 1 OR LoanNo = 2", "Due IS NULL", "(LoanNo = 1 OR LoanNo = 2) AND Due IS NULL")]
    [InlineData("(LoanNo = 1 OR LoanNo = 2)", "Due IS NULL", "((LoanNo = 1 OR LoanNo = 2)) AND Due IS NULL")]
    [InlineData("LoanNo = 1 -- 備註", "Due IS NULL", "LoanNo = 1 -- 備註\r\nAND Due IS NULL")]
    [InlineData("LoanNo = 1 OR LoanNo = 2 -- 備註", "Due IS NULL", "(LoanNo = 1 OR LoanNo = 2 -- 備註\r\n) AND Due IS NULL")]
    [InlineData("LoanNo =", "Due IS NULL", "LoanNo = AND Due IS NULL")]
    public void 接在現有條件後面不改變原本的意思(string text, string addition, string expected) =>
        Assert.Equal(expected, SqlRowCondition.Append(text, addition));

    /// <summary>尾端註解不能吃掉外層的右括號。</summary>
    [Fact]
    public void 接進敘述時前後換行() =>
        Assert.Equal("(\nLoanNo = 1 -- 備註\n)", SqlRowCondition.TryParse("LoanNo = 1 -- 備註", out _)!.ToPredicate("\n"));
}
