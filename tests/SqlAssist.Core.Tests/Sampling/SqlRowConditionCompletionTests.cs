using System.Linq;
using SqlAssist.Core.Sampling;
using Xunit;

namespace SqlAssist.Core.Tests.Sampling;

/// <summary>條件列的欄名建議；游標寫成 <c>|</c>。</summary>
public sealed class SqlRowConditionCompletionTests
{
    private static readonly SqlConditionColumn[] Columns =
    {
        new("LoanNo", "借閱編號"),
        new("ReaderNo", "讀者編號"),
        new("BranchCode", "分館"),
        new("Order No", "訂單"),
        new("OrderKind", null),
    };

    [Theory]
    [InlineData("Lo|", "LoanNo")]
    [InlineData("no|", "LoanNo,ReaderNo,Order No")]
    [InlineData("讀者|", "ReaderNo")]
    [InlineData("LoanNo = 1 AND re|", "ReaderNo")]
    [InlineData("LoanNo = 1 AND|", "")]
    [InlineData("LoanNo = 1 OR|", "Order No,OrderKind")]
    [InlineData("[Order N|", "Order No")]
    [InlineData("LoanNo|", "")]
    [InlineData("|", "")]
    [InlineData("LoanNo = 1|", "")]
    [InlineData("LoanNo = 'Re|'", "")]
    [InlineData("LoanNo = 1 -- Re|", "")]
    [InlineData("c.Re|", "")]
    [InlineData("@Re|", "")]
    [InlineData("zz|", "")]
    public void 只在打欄名時建議(string text, string expected)
    {
        var completion = Find(text);

        Assert.Equal(expected, string.Join(",", completion.Columns.Select(column => column.Name)));
    }

    [Theory]
    [InlineData("re| = 1", "ReaderNo| = 1")]
    [InlineData("Re|ader = 1", "ReaderNo| = 1")]
    [InlineData("訂單|", "[Order No]|")]
    [InlineData("[Order N|] = 1", "[Order No]| = 1")]
    [InlineData("LoanNo = 1 AND 分|", "LoanNo = 1 AND BranchCode|")]
    public void 接受時換掉正在打的那一段(string text, string expected)
    {
        var completion = Find(text);

        var (accepted, caret) = completion.Accept(text.Replace("|", ""), completion.Columns[0]);

        Assert.Equal(expected, accepted.Insert(caret, "|"));
    }

    [Fact]
    public void 最多給指定的個數() => Assert.Single(Find("no|", 1).Columns);

    private static SqlRowConditionCompletion Find(string text, int maximum = 5) =>
        SqlRowConditionCompletion.Find(text.Replace("|", ""), text.IndexOf('|'), Columns, maximum);
}
