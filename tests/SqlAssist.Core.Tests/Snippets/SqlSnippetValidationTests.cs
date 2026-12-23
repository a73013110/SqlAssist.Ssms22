using System.Linq;
using SqlAssist.Core.Localization;
using SqlAssist.Core.Snippets;
using Xunit;

namespace SqlAssist.Core.Tests.Snippets;

/// <remarks>
/// 兩條規則原本只在管理介面存檔時跑，直接手改 <c>%APPDATA%\SqlAssist\snippets.json</c>
/// 的人完全繞得過去。載入時因此重跑同一份規則，但只回報不修資料：撞關鍵字的捷徑
/// 與重複的包夾錨點照樣留在清單裡，安靜地丟掉那一筆的話，使用者只會發現片段消失
/// 而沒有任何說明。
/// </remarks>
public sealed class SqlSnippetValidationTests
{
    [Fact]
    public void 沒有手改過的內建片段一筆都不會被標成不符規則()
    {
        var configuration = SqlSnippetMerger.Merge(SqlSnippetDefaults.Current, SqlSnippetDocument.Empty);

        Assert.All(configuration.Entries, entry => Assert.Null(entry.ValidationError));
    }

    [Fact]
    public void 手改進來的關鍵字捷徑被標出來但仍然留著()
    {
        var merged = Merge(new SqlSnippet("select", "SELECT $columns$$end$;", id: "user.keyword"));

        var entry = merged.Entries.Single(item => item.Snippet.Id == "user.keyword");
        Assert.Contains("關鍵字", entry.ValidationError);

        // 只回報不修資料：整份 JSON 壞掉才切唯讀，這一筆連建議清單都還在。
        var kept = Assert.Single(merged.Library.Snippets, item => item.Shortcut == "select");
        Assert.Equal("user.keyword", kept.Id);
    }

    [Fact]
    public void 手改進來的重複包夾錨點被標出來()
    {
        var merged = Merge(new SqlSnippet(
            "twice",
            "BEGIN\n    $surround$\nEND\nELSE\nBEGIN\n    $surround$\nEND",
            id: "user.twice"));

        var entry = merged.Entries.Single(item => item.Snippet.Id == "user.twice");
        Assert.Contains("$surround$", entry.ValidationError);
    }

    /// <remarks>
    /// 被遮住的那一筆讓開捷徑那一條：撞名是計算結果不是錯誤，標成不符規則會讓
    /// 使用者連別的欄位都存不回去。同一筆的包夾錨點仍然要檢查——它與撞名無關。
    /// </remarks>
    [Fact]
    public void 被遮住的內建片段不因撞名被標成不符規則()
    {
        var merged = Merge(new SqlSnippet("ssf", "SELECT 1$end$;", id: "user.ssf"));

        var shadowed = merged.Entries.Single(item => item.Snippet.Id == "builtin.ssf");
        Assert.True(shadowed.IsShadowed);
        Assert.Null(shadowed.ValidationError);
    }

    /// <remarks>
    /// 管理介面存檔與載入標示走同一個進入點；分岔的症狀是清單上沒有標記的那一筆
    /// 在按下儲存時突然被退回。
    /// </remarks>
    [Theory]
    [InlineData("select", "SELECT 1;", false, false)]
    [InlineData("select", "SELECT 1;", true, true)]
    [InlineData("mine", "SELECT 1;", false, true)]
    [InlineData("mine", "BEGIN $surround$ $surround$ END", true, false)]
    [InlineData("", "SELECT 1;", false, false)]
    public void 存檔與載入共用同一份判斷(string shortcut, string code, bool shadowed, bool expected)
    {
        Assert.Equal(expected, SqlSnippetValidation.Validate(shortcut, code, shadowed, out var error));
        Assert.Equal(expected, error.Length == 0);
    }

    [Fact]
    public void 驗證訊息用目前的介面語言()
    {
        using (SqlText.Use(SqlLanguage.Find("en")!))
        {
            Assert.False(SqlSnippetValidation.ValidateShortcut("select", out var error));
            Assert.Equal("The shortcut can't be the same as the T-SQL keyword \"SELECT\".", error);
        }
    }

    [Fact]
    public void 蓋過內建捷徑的自訂片段存得回去()
    {
        var builtIn = SqlSnippetDefaults.Current.Snippets[0];
        var merged = Merge(new SqlSnippet(builtIn.Shortcut, "SELECT LoanNo FROM Loan;$end$", id: "user.override"));

        Assert.Contains(merged.Entries, entry => entry.IsShadowed && entry.Snippet.Id == builtIn.Id);
        Assert.Equal(-1, SqlSnippetValidation.FindInvalid(merged.Entries, out var error));
        Assert.Empty(error);
    }

    [Theory]
    [InlineData("loan", "SELECT 2;", "已經有人用了")]
    [InlineData("LOAN", "SELECT 2;", "已經有人用了")]
    [InlineData("copy", "  ", "還沒有程式碼")]
    [InlineData("select", "SELECT 2;", "關鍵字")]
    public void 存檔前指出第一筆存不得的(string shortcut, string code, string expected)
    {
        var entries = new[] { Entry("loan", "SELECT 1;"), Entry(shortcut, code), Entry("", "") };

        Assert.Equal(1, SqlSnippetValidation.FindInvalid(entries, out var error));
        Assert.Contains(expected, error);
    }

    [Fact]
    public void 停用的片段不檢查也不佔捷徑()
    {
        var entries = new[] { Entry("loan", "", disabled: true), Entry("loan", "SELECT 1;") };

        Assert.Equal(-1, SqlSnippetValidation.FindInvalid(entries, out _));
    }

    [Fact]
    public void 新捷徑避開已經有人用的()
    {
        Assert.Equal("new", SqlSnippetValidation.NextShortcut("new", new[] { "loan" }));
        Assert.Equal("new3", SqlSnippetValidation.NextShortcut("new", new[] { "NEW", "new2", "new4" }));
    }

    private static SqlSnippetConfigurationEntry Entry(string shortcut, string code, bool disabled = false) =>
        new(new SqlSnippet(shortcut, code, id: "user." + shortcut), false, false, disabled);

    private static SqlSnippetConfiguration Merge(SqlSnippet custom)
    {
        return SqlSnippetMerger.Merge(
            SqlSnippetDefaults.Current,
            new SqlSnippetDocument(2, new[] { new SqlSnippetOverride(custom.Id, false, custom) }));
    }
}
