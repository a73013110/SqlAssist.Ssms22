using System.Linq;
using SqlAssist.Core.Parsing;
using Xunit;

namespace SqlAssist.Core.Tests.Parsing;

public sealed class SqlTokenNavigatorTests
{
    /// <summary>位置換索引改成二分；每一個位置都要與從頭數起的答案相同。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("SELECT")]
    [InlineData("  SELECT r.ReaderId,[Reader Name] FROM dbo.Lib_Reader r -- 讀者\r\nWHERE r.ReaderId>=@id  ")]
    public void 位置換索引與逐一比對相同(string sql)
    {
        var tokens = SqlTokenizer.Tokenize(sql);

        for (var position = -1; position <= sql.Length + 1; position++)
        {
            Assert.Equal(tokens.Count(token => token.Start < position), SqlTokenNavigator.CountStartingBefore(tokens, position));
            Assert.Equal(tokens.Count(token => token.End <= position), SqlTokenNavigator.CountEndingBy(tokens, position));
            Assert.Equal(
                tokens.Select((token, index) => (token, index)).Where(pair => pair.token.Start == position)
                    .Select(pair => pair.index).DefaultIfEmpty(-1).Single(),
                SqlTokenNavigator.FindStartingAt(tokens, position));
        }
    }
}
