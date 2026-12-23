using SqlAssist.Core.Parsing;
using Xunit;

namespace SqlAssist.Core.Tests.Parsing;

public sealed class SqlIdentifierScannerTests
{
    private static SqlIdentifierReference? FindAtMarker(string textWithMarker)
    {
        var input = SqlWithCaret.Parse(textWithMarker);
        return SqlIdentifierScanner.FindAt(input.Text, input.Caret);
    }

    [Theory]
    [InlineData("SELECT * FROM Lib|_Reader")]
    [InlineData("SELECT * FROM |Lib_Reader")]
    [InlineData("SELECT * FROM Lib_Reader|")]
    public void 找出游標所在的識別字(string text)
    {
        var reference = FindAtMarker(text);

        Assert.NotNull(reference);
        Assert.Equal("Lib_Reader", reference!.Name);
        Assert.Null(reference.Qualifier);
    }

    [Fact]
    public void 回報識別字在原文中的位置()
    {
        var reference = FindAtMarker("SELECT * FROM Lib|_Reader");

        Assert.NotNull(reference);
        Assert.Equal(14, reference!.Start);
        Assert.Equal("Lib_Reader".Length, reference.Length);
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.Lib|_Reader", "dbo", "Lib_Reader")]
    [InlineData("SELECT * FROM [dbo].[Lib|_Reader]", "dbo", "Lib_Reader")]
    [InlineData("SELECT * FROM dbo.[Lib|_Reader]", "dbo", "Lib_Reader")]
    [InlineData("SELECT * FROM [dbo].Lib|_Reader", "dbo", "Lib_Reader")]
    public void 解析結構描述限定字(string text, string qualifier, string name)
    {
        var reference = FindAtMarker(text);

        Assert.NotNull(reference);
        Assert.Equal(name, reference!.Name);
        Assert.Equal(qualifier, reference.Qualifier);
    }

    [Fact]
    public void 限定形式的範圍涵蓋結構描述()
    {
        var reference = FindAtMarker("SELECT * FROM dbo.Lib|_Reader");

        Assert.NotNull(reference);
        Assert.Equal(14, reference!.Start);
        Assert.Equal("dbo.Lib_Reader".Length, reference.Length);
    }

    [Fact]
    public void 別名限定也會被解析為限定詞()
    {
        var reference = FindAtMarker("SELECT u.User|Name FROM Lib_Reader AS u");

        Assert.NotNull(reference);
        Assert.Equal("UserName", reference!.Name);
        Assert.Equal("u", reference.Qualifier);
    }

    [Fact]
    public void 方括號識別字內部可以解析()
    {
        var reference = FindAtMarker("SELECT * FROM [Loan De|tail]");

        Assert.NotNull(reference);
        Assert.Equal("Loan Detail", reference!.Name);
    }

    [Fact]
    public void 方括號內的跳脫右括號會還原()
    {
        var reference = FindAtMarker("SELECT * FROM [Weird]]Na|me]");

        Assert.NotNull(reference);
        Assert.Equal("Weird]Name", reference!.Name);
    }

    [Fact]
    public void 暫存表名稱可以解析()
    {
        var reference = FindAtMarker("SELECT * FROM #Tem|pLoans");

        Assert.NotNull(reference);
        Assert.Equal("#TempLoans", reference!.Name);
    }

    /// <summary>組動態 SQL 的常見寫法：括號與引號在字串裡，中間的運算式不是一個括起來的名稱。</summary>
    [Theory]
    [InlineData("SET @sql = '[' + @na|me + ']'", "@name")]
    [InlineData("SET @sql = '\"' + Rea|der + '\"'", "Reader")]
    [InlineData("SET @sql = '[' + DB_NA|ME() + '].dbo.Loan'", "DB_NAME")]
    [InlineData("SELECT /* [ */ Rea|der /* ] */", "Reader")]
    public void 字串與註解裡的括號不算識別字的邊界(string text, string expected)
    {
        Assert.Equal(expected, FindAtMarker(text)?.Name);
    }

    /// <summary>點號後面還沒寫欄位時，隔著空白的子句關鍵字不是這個名稱的一段。</summary>
    [Theory]
    [InlineData("SELECT Lo|an. FROM dbo.Loan", "Loan", null)]
    [InlineData("SELECT x FROM .Lo|an", "Loan", null)]
    [InlineData("SELECT dbo.|Loan", "Loan", "dbo")]
    [InlineData("SELECT dbo|.\nLoan", "dbo", null)]
    [InlineData("SELECT [dbo]|.Loan", "Loan", "dbo")]
    public void 名稱只跨過同一行相連的段(string text, string name, string? qualifier)
    {
        var input = SqlWithCaret.Parse(text);
        var reference = SqlIdentifierScanner.FindNameAt(new SqlScriptTokens(input.Text), input.Caret, _ => false);

        Assert.Equal(name, reference?.Name);
        Assert.Equal(qualifier, reference?.Qualifier);
    }

    [Theory]
    [InlineData("SELECT 'Lib|_Reader'")]
    [InlineData("-- SELECT * FROM Lib|_Reader")]
    [InlineData("/* Lib|_Reader */")]
    public void 字串與註解內不解析(string text)
    {
        Assert.Null(FindAtMarker(text));
    }

    [Theory]
    [InlineData("SELECT * FROM Lib_Reader |")]
    [InlineData("SELECT *| FROM Lib_Reader")]
    public void 不在識別字上時回傳null(string text)
    {
        Assert.Null(FindAtMarker(text));
    }

    [Fact]
    public void 空字串回傳null()
    {
        Assert.Null(SqlIdentifierScanner.FindAt(string.Empty, 0));
    }

    [Fact]
    public void 位置超出範圍時回傳null()
    {
        Assert.Null(SqlIdentifierScanner.FindAt("SELECT", 99));
        Assert.Null(SqlIdentifierScanner.FindAt("SELECT", -1));
    }
}
