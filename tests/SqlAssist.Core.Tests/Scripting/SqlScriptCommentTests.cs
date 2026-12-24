using System.Text;
using SqlAssist.Core.Scripting;
using Xunit;

namespace SqlAssist.Core.Tests.Scripting;

/// <summary>名稱可以含換行；寫進註解之後，換行後面的字不能變成可執行的 SQL。</summary>
public sealed class SqlScriptCommentTests
{
    [Theory]
    [InlineData("a\r\nDROP TABLE t")]
    [InlineData("a\nDROP TABLE t")]
    [InlineData("a\rDROP TABLE t")]
    public void 整行註解有幾行就寫幾行(string text)
    {
        var builder = new StringBuilder();

        SqlScriptComment.AppendLine(builder, text, "\r\n");

        Assert.Equal("-- a\r\n-- DROP TABLE t\r\n", builder.ToString());
    }

    [Fact]
    public void 行尾註解收成一行()
    {
        var builder = new StringBuilder("0, ");

        SqlScriptComment.AppendTrailing(builder, "a\r\nDROP TABLE t");

        Assert.Equal("0, -- a  DROP TABLE t", builder.ToString());
    }
}
