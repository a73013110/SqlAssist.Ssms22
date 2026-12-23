using SqlAssist.Core.Parsing;
using Xunit;

namespace SqlAssist.Core.Tests.Parsing;

public sealed class SqlLexicalContextTests
{
    /// <summary>
    /// 分段讀的界線落在兩個字元的記號中間（<c>-|-</c>、<c>'|'</c>、<c>]|]</c>、<c>*|/</c>）時，答案與沒有前文時相同。
    /// </summary>
    [Theory]
    [InlineData("-- it's", SqlLexicalState.LineComment, 0)]
    [InlineData("/* ' */ x", SqlLexicalState.Code, -1)]
    [InlineData("/* '", SqlLexicalState.BlockComment, 0)]
    [InlineData("'it''s", SqlLexicalState.String, 0)]
    [InlineData("'it''s' x", SqlLexicalState.Code, -1)]
    [InlineData("[a]]b", SqlLexicalState.BracketedIdentifier, 0)]
    [InlineData("\"a\"\"b", SqlLexicalState.QuotedIdentifier, 0)]
    public void 分段的界線落在哪裡都不改變答案(string tail, SqlLexicalState expected, int start)
    {
        for (var padding = SqlLexicalContext.ChunkLength - tail.Length - 1; padding <= SqlLexicalContext.ChunkLength + 1; padding++)
        {
            var sql = new string(' ', padding) + tail;

            Assert.Equal(expected, SqlLexicalContext.GetState(sql, sql.Length, out var found));
            Assert.Equal(start < 0 ? -1 : padding + start, found);
        }
    }

    [Fact]
    public void 空的文字是程式碼()
    {
        Assert.True(SqlLexicalContext.IsCode(string.Empty, 0));
    }
}
