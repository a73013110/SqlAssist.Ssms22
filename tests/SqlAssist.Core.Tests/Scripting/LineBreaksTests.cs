using SqlAssist.Core.Scripting;
using Xunit;

namespace SqlAssist.Core.Tests.Scripting;

public sealed class LineBreaksTests
{
    [Theory]
    [InlineData(null, "\n", "")]
    [InlineData("", "\n", "")]
    [InlineData("a\r\nb\nc\rd", "\r\n", "a\r\nb\r\nc\r\nd")]
    [InlineData("a\r\nb\nc\rd", "\n", "a\nb\nc\nd")]
    [InlineData("\r\r\n\n", "\n", "\n\n\n")]
    [InlineData("a\r", "\r\n", "a\r\n")]
    public void 三種換行都換成同一種(string? text, string lineBreak, string expected) =>
        Assert.Equal(expected, LineBreaks.Unify(text, lineBreak));

    [Theory]
    [InlineData("SELECT 1\r\nGO\r\n", "\r\n")]
    [InlineData("SELECT 1\nGO\n", "\n")]
    [InlineData("SELECT 1", "\r\n")]
    public void 本來就一致時不複製(string text, string lineBreak) =>
        Assert.Same(text, LineBreaks.Unify(text, lineBreak));

    [Fact]
    public void 切行時CRLF只算一個而結尾的換行留一個空字串() =>
        Assert.Equal(new[] { "a", "b", "", "c", "" }, LineBreaks.Split("a\r\nb\n\rc\r\n"));
}
