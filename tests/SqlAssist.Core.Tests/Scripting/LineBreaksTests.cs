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

    /// <summary>長度不變，對著原文算出來的命中位置才照樣用得上。</summary>
    [Theory]
    [InlineData("", "")]
    [InlineData("a\r\nb", "a ↵b")]
    [InlineData("a\nb\rc", "a↵b↵c")]
    [InlineData("a\r\n\r\nb\r", "a ↵ ↵b↵")]
    public void 收成一段時每個換行標一個記號_長度不變(string text, string expected)
    {
        Assert.Equal(expected, LineBreaks.MarkAll(text));
        Assert.Equal(text.Length, expected.Length);
    }

    [Fact]
    public void 沒有換行時不複製()
    {
        const string text = "Lib_Reader";
        Assert.Same(text, LineBreaks.MarkAll(text));
    }

    [Fact]
    public void 切行時CRLF只算一個而結尾的換行留一個空字串() =>
        Assert.Equal(new[] { "a", "b", "", "c", "" }, LineBreaks.Split("a\r\nb\n\rc\r\n"));
}
