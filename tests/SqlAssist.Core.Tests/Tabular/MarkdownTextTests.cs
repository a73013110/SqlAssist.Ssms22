using SqlAssist.Core.Tabular;
using Xunit;

namespace SqlAssist.Core.Tests.Tabular;

public sealed class MarkdownTextTests
{
    [Theory]
    [InlineData("a|b", @"a\|b")]
    [InlineData(@"a\|b", @"a\\\|b")]
    [InlineData("<b>借出</b>", @"\<b>借出\</b>")]
    [InlineData(@"\\srv\Loan", @"\\\srv\Loan")]
    [InlineData("[dbo].[fn_Loan](1)", @"[dbo].[fn_Loan\](1)")]
    [InlineData("&lt;", @"\&lt;")]
    [InlineData("_x_", @"\_x\_")]
    public void 會被當成標記的位置才跳脫(string text, string expected) =>
        Assert.Equal(expected, MarkdownText.Escape(text));

    /// <remarks>貼出去的原始碼要讀得下去；沒有作用的字元加了反斜線只是雜訊。</remarks>
    [Theory]
    [InlineData("Lib_Reader")]
    [InlineData(@"C:\Loan\2024")]
    [InlineData("a < 1 AND b > 2 & c")]
    [InlineData("[dbo].[Loan]")]
    [InlineData("借閱 (Loan) #1 - 逾期")]
    public void 沒有作用的字元照原樣(string text) => Assert.Same(text, MarkdownText.Escape(text));

    [Fact]
    public void 一格裡的換行換成換行標籤()
    {
        Assert.Equal(@"a\|b<br>c<br>d", MarkdownText.Cell("a|b\r\nc\nd"));
        Assert.Equal(string.Empty, MarkdownText.Cell(null));
    }

    [Fact]
    public void 行內程式碼只跳脫直線()
    {
        Assert.Equal(@"`(N'*a\|b*')`", MarkdownText.Code("(N'*a|b*')"));
        Assert.Equal("`` a`b ``", MarkdownText.Code("a`b"));
        Assert.Equal(string.Empty, MarkdownText.Code(null));
    }
}
