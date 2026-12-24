using System;
using System.Linq;
using SqlAssist.Core.Matching;
using SqlAssist.Core.Search;
using SqlAssist.Ssms22.Search;
using Xunit;

namespace SqlAssist.Ssms22.Tests.Search;

public sealed class SqlSearchDefinitionHighlightTests
{
    private const string TableScript =
        "-- 物件：[dbo].[Loan]\r\n" +
        "SET ANSI_NULLS ON;\r\n" +
        "CREATE TABLE [dbo].[Loan]\r\n" +
        "(\r\n" +
        "    [LoanId] int NOT NULL,\r\n" +
        "    [CopyNo] int NOT NULL\r\n" +
        ");\r\n";

    [Fact]
    public void 資料行命中落在那一欄的定義上()
    {
        var hit = Hit(SearchMatchTarget.Column, "CopyNo", new MatchSpan(0, 6));

        var spans = SqlSearchDefinitionHighlight.Locate(hit, TableScript).Spans;

        var span = Assert.Single(spans);
        Assert.Equal("CopyNo", TableScript.Substring(span.Start, span.Length));
        // 落在資料行那一行，不是檔頭註解那一行。
        Assert.Contains("[CopyNo]", LineAt(TableScript, span.Start), StringComparison.Ordinal);
    }

    /// <remarks>
    /// 檔頭註解裡也有物件名稱；停在那裡等於把使用者帶到一行註解上，而他要看的是 CREATE。
    /// </remarks>
    [Fact]
    public void 名稱命中跳過檔頭註解落在CREATE那一行()
    {
        var hit = Hit(SearchMatchTarget.Name, "Loan", new MatchSpan(0, 4));

        var span = Assert.Single(SqlSearchDefinitionHighlight.Locate(hit, TableScript).Spans);

        Assert.StartsWith("CREATE TABLE", LineAt(TableScript, span.Start), StringComparison.Ordinal);
    }

    [Fact]
    public void 名稱命中只有部分字元時只標那幾個字()
    {
        var hit = Hit(SearchMatchTarget.Name, "Loan", new MatchSpan(0, 2));

        var span = Assert.Single(SqlSearchDefinitionHighlight.Locate(hit, TableScript).Spans);

        Assert.Equal("Lo", TableScript.Substring(span.Start, span.Length));
    }

    [Fact]
    public void 本文命中落在定義裡的那一行()
    {
        const string script =
            "-- 物件：[dbo].[usp_GetLoan]\r\n" +
            "ALTER PROCEDURE [dbo].[usp_GetLoan]\r\n" +
            "AS\r\n" +
            "    SELECT CopyNo FROM dbo.Loan WHERE LoanId = @LoanId;\r\n";
        var hit = Hit(SearchMatchTarget.Text, "    SELECT CopyNo FROM dbo.Loan WHERE LoanId = @LoanId;", new MatchSpan(11, 6));

        var span = Assert.Single(SqlSearchDefinitionHighlight.Locate(hit, script).Spans);

        Assert.Equal("CopyNo", script.Substring(span.Start, span.Length));
    }

    /// <remarks>
    /// 定義自己以註解開頭時，跳過檔頭會連命中那一行一起跳掉；本文命中因此從頭找。
    /// </remarks>
    [Fact]
    public void 本文命中認得定義開頭的註解()
    {
        const string script = "-- 借閱明細：Loan\r\nALTER VIEW [dbo].[v_Loan]\r\n";
        var hit = Hit(SearchMatchTarget.Text, "-- 借閱明細：Loan", new MatchSpan(8, 4));

        var span = Assert.Single(SqlSearchDefinitionHighlight.Locate(hit, script).Spans);

        Assert.Equal("Loan", script.Substring(span.Start, span.Length));
    }

    [Fact]
    public void 對不上時整組放棄不猜位置()
    {
        var hit = Hit(SearchMatchTarget.Text, "SELECT * FROM dbo.Branch;", new MatchSpan(18, 6));

        Assert.Empty(SqlSearchDefinitionHighlight.Locate(hit, TableScript).Spans);
    }

    [Fact]
    public void 沒有命中區段或沒有指令碼時不標()
    {
        Assert.Empty(SqlSearchDefinitionHighlight.Locate(Hit(SearchMatchTarget.Name, "Loan"), TableScript).Spans);
        Assert.Empty(SqlSearchDefinitionHighlight.Locate(Hit(SearchMatchTarget.Name, "Loan", new MatchSpan(0, 4)), "").Spans);
    }

    /// <remarks>
    /// 取不到定義時整段是註解；那一份裡沒有 CREATE，命中也就沒有位置可以對——不標比標錯好。
    /// </remarks>
    [Fact]
    public void 整段註解的降級輸出仍對得上名稱()
    {
        const string script =
            "-- 無法為 [dbo].[Loan]（Table）產生可以執行的指令碼。\r\n" +
            "-- 查不到任何資料行。\r\n";
        var hit = Hit(SearchMatchTarget.Name, "Loan", new MatchSpan(0, 4));

        // 跳過檔頭之後整份都是註解，所以第二輪從頭再找一次，標在註解裡那個名稱上。
        var span = Assert.Single(SqlSearchDefinitionHighlight.Locate(hit, script).Spans);

        Assert.Equal("Loan", script.Substring(span.Start, span.Length));
    }

    /// <summary>
    /// 同一個名稱在定義裡出現幾次就標幾次。
    /// </summary>
    /// <remarks>
    /// 資料行名稱在 <c>CREATE TABLE</c> 裡出現一次，在後面那一串 <c>sp_addextendedproperty</c>
    /// 裡還會再出現一次；只標第一次的話「下一個命中」走不到第二處。
    /// </remarks>
    [Fact]
    public void 同一個名稱的每一次出現都標出來()
    {
        var script = TableScript + "EXEC sp_addextendedproperty N'MS_Description', N'複本編號', 'COLUMN', N'CopyNo';\r\n";
        var hit = Hit(SearchMatchTarget.Column, "CopyNo", new MatchSpan(0, 6));

        var spans = SqlSearchDefinitionHighlight.Locate(hit, script).Spans;

        Assert.Equal(2, spans.Count);
        Assert.All(spans, span => Assert.Equal("CopyNo", script.Substring(span.Start, span.Length)));
        Assert.True(spans[0].Start < spans[1].Start);
    }

    /// <summary>併進同一列的那幾筆命中全部算進來，由前到後排好。</summary>
    /// <remarks>
    /// 只讀代表那一筆的症狀是一張靠三個資料行命中的表只標得出其中一行，
    /// 而使用者要找的可能正是另外兩行。
    /// </remarks>
    [Fact]
    public void 併進來的命中一起標()
    {
        var hit = Hit(SearchMatchTarget.Column, "LoanId", new MatchSpan(0, 4))
            .WithMerged(new[] { Hit(SearchMatchTarget.Column, "CopyNo", new MatchSpan(0, 6)) });

        var spans = SqlSearchDefinitionHighlight.Locate(hit, TableScript).Spans;

        Assert.Equal(
            new[] { "Loan", "CopyNo" },
            spans.Select(span => TableScript.Substring(span.Start, span.Length)));
    }

    /// <summary>兩筆命中指向同一塊文字時併成一段，不切兩次。</summary>
    /// <remarks>
    /// 重疊的區段會讓文件那一層把同一段文字切兩次，而第二次的起點已經落在前一段裡面，
    /// 畫出來是一段錯位的底色。
    /// </remarks>
    [Fact]
    public void 重疊的命中併成一段()
    {
        var hit = Hit(SearchMatchTarget.Column, "CopyNo", new MatchSpan(0, 4))
            .WithMerged(new[] { Hit(SearchMatchTarget.Column, "CopyNo", new MatchSpan(0, 6)) });

        var span = Assert.Single(SqlSearchDefinitionHighlight.Locate(hit, TableScript).Spans);

        Assert.Equal("CopyNo", TableScript.Substring(span.Start, span.Length));
    }

    /// <summary>超過上限只標前面那幾處，而且說得出口。</summary>
    /// <remarks>
    /// 少標了幾處卻不說的症狀最糟：使用者按到最後一處就以為看完了。
    /// </remarks>
    [Fact]
    public void 超過上限時截斷並回報()
    {
        var builder = new System.Text.StringBuilder("CREATE TABLE [dbo].[Loan] (\r\n");
        for (var index = 0; index <= MatchHighlights.Maximum; index++)
            builder.Append("    [CopyNo] int, -- ").Append(index).Append("\r\n");
        var script = builder.Append(");\r\n").ToString();

        var highlights = SqlSearchDefinitionHighlight.Locate(
            Hit(SearchMatchTarget.Column, "CopyNo", new MatchSpan(0, 6)), script);

        Assert.True(highlights.IsTruncated);
        Assert.Equal(MatchHighlights.Maximum, highlights.Count);
    }

    private static SearchHit Hit(SearchMatchTarget target, string snippet, params MatchSpan[] spans) =>
        new("catalog", "catalog.table", target, "[dbo].[Loan]", "key", 100, null, snippet, spans);

    private static string LineAt(string text, int offset)
    {
        var start = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        var end = text.IndexOf('\n', offset);
        return text.Substring(start, (end < 0 ? text.Length : end) - start).Trim();
    }
}
