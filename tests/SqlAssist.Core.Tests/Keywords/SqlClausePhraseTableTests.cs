using System;
using System.IO;
using System.Linq;
using SqlAssist.Core.Keywords;
using Xunit;

namespace SqlAssist.Core.Tests.Keywords;

public sealed class SqlClausePhraseTableTests
{
    [Fact]
    public void Read_每一欄對到片語的屬性()
    {
        var phrases = SqlClausePhraseTable.Read(new StringReader(
            "# 註解\n" +
            "SET TRAN\tStatementStart, BlockStart\tSET TRAN \tISOLATION LEVEL|READ\tCVE\n" +
            "\tStatementStart\t\tENABLE\tA\n" +
            "SET ROWCOUNT\tAny\tSET ROWCOUNT \t\t-\n"));

        Assert.Equal(3, phrases.Length);

        Assert.Equal("SET TRAN", phrases[0].Pattern);
        Assert.Equal(SqlKeywordPosition.StatementStart | SqlKeywordPosition.BlockStart, phrases[0].After);
        Assert.Equal("SET TRAN ", phrases[0].Probe);
        Assert.Equal(new[] { "ISOLATION LEVEL", "READ" }, phrases[0].Words);
        Assert.True(phrases[0] is { IsClosed: true, TakesVariable: true, EndsStatement: true, TakesName: false, IsAdditive: false });

        Assert.True(phrases[1] is { Pattern: "", Probe: "", IsAdditive: true, IsClosed: false });

        Assert.Empty(phrases[2].Words);
        Assert.False(phrases[2].IsClosed);
    }

    [Theory]
    [InlineData("SET\tStatementStart\tSET \tTRAN")]
    [InlineData("SET\tStatementStart\tSET \tTRAN\tX")]
    public void Read_欄數或旗標不對時報錯(string row)
    {
        Assert.Throws<FormatException>(() => SqlClausePhraseTable.Read(new StringReader(row)));
    }

    [Fact]
    public void 語句開頭的附加片語與關鍵字目錄的那一份一致()
    {
        var starters = SqlClausePhraseCatalog.All
            .Where(phrase => phrase.IsAdditive && phrase.Pattern.Length == 0 &&
                (phrase.After & SqlKeywordPosition.StatementStart) != SqlKeywordPosition.None)
            .SelectMany(phrase => phrase.Words);

        Assert.Equal(starters, SqlKeywordCatalogData.PhraseStatementStarters);
    }
}
