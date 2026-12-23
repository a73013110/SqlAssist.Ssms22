using System;
using SqlAssist.Core.Completion;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Parsing;
using Xunit;
using System.Linq;
using SqlAssist.Core.Localization;

namespace SqlAssist.Core.Tests.Keywords;

public sealed class SqlBuiltInDocCatalogTests
{
    /// <summary>
    /// 提示視窗不會自己斷行，說明超過這個長度就會被畫成省略號。
    /// </summary>
    /// <remarks>
    /// 值取自 <c>Metadata/Formatting/SqlDescriptionText.DefaultMaximumLength</c>；
    /// Core 的測試看不到 Metadata，所以在這裡重寫一次。兩邊分歧的代價只是多一個省略號，
    /// 不是錯誤——真正要守的是「我們自己寫的說明不該被自己截斷」。
    /// </remarks>
    private const int MaximumSummaryLength = 60;

    /// <summary>範例是一行程式碼，太寬的提示會被螢幕邊界切掉。</summary>
    private const int MaximumExampleLength = 90;

    /// <summary>
    /// QuickInfo 只顯示第一段，「單行、不超過 <see cref="MaximumExampleLength"/>」只套用第一段；
    /// 第二段以後只在浮動視窗顯示，改成「不超過這麼多行」，不逐行限長。
    /// </summary>
    private const int MaximumExampleLinesAfterFirst = 15;

    [Fact]
    public void 內建說明資源載入成功()
    {
        Assert.Null(SqlBuiltInDocCatalog.LastError);
        Assert.NotEmpty(SqlBuiltInDocCatalog.DocumentedNames);
    }

    [Theory]
    [InlineData("CONVERT")]
    [InlineData("convert")]
    [InlineData("DATEDIFF")]
    public void 函式帶回簽章用途與範例(string name)
    {
        Assert.True(SqlBuiltInDocCatalog.TryGet(name, SqlBuiltInKind.Function, out var doc));

        Assert.Equal(name.ToUpperInvariant(), doc.Name);
        Assert.Equal(SqlBuiltInKind.Function, doc.Kind);
        Assert.NotEqual(string.Empty, doc.Signature);
        Assert.NotEqual(string.Empty, doc.Summary);
        Assert.NotEmpty(doc.Examples);
        Assert.NotEqual(string.Empty, doc.Examples[0].Sql);
        Assert.StartsWith("https://learn.microsoft.com/", doc.DocsUrl, StringComparison.Ordinal);
    }

    /// <summary>
    /// 與關鍵字重疊的名稱在建議清單裡讓給了關鍵字目錄，但提示照樣答得出來。
    /// </summary>
    /// <remarks>
    /// 少了這一條，最常被停上去問引數順序的 <c>CONVERT</c> 與 <c>LEFT</c> 正好一個都沒有。
    /// </remarks>
    [Fact]
    public void 讓給關鍵字的名稱仍查得到說明()
    {
        Assert.DoesNotContain(
            SqlFunctionCatalog.All,
            suggestion => suggestion.DisplayText == "CONVERT");

        Assert.True(SqlBuiltInDocCatalog.TryGet("LEFT", SqlBuiltInKind.Function, out var left));
        Assert.Equal("LEFT(value, length)", left.Signature);
    }

    /// <summary>型別的一行說明唯一出處是 SqlDataTypeCatalog；JSON 不再寫一次。</summary>
    [Fact]
    public void 型別的說明沿用型別目錄()
    {
        Assert.True(SqlBuiltInDocCatalog.TryGet("nvarchar", SqlBuiltInKind.DataType, out var doc));

        Assert.Equal(SqlBuiltInKind.DataType, doc.Kind);
        Assert.Equal(string.Empty, doc.Signature);
        Assert.True(SqlDataTypeCatalog.TryGetDescription("NVARCHAR", out var description));
        Assert.Equal(description, doc.Summary);
        Assert.NotEmpty(doc.Examples);
    }

    /// <summary>
    /// 每一個內建函式都要有一行用途與一段範例，「一半有一半沒有」就是建置失敗。
    /// </summary>
    /// <remarks>
    /// 問的是 <see cref="SqlFunctionCatalog.Names"/> 而不是 <c>All</c>：後者把與關鍵字
    /// 重疊的名稱讓給了關鍵字目錄，而 <c>CONVERT</c>、<c>LEFT</c> 正是最常被停上去問的
    /// 那幾個，拿建議清單那一份反推等於漏掉最該守的名稱。
    /// </remarks>
    [Fact]
    public void 每一個內建函式都寫過用途與範例()
    {
        Assert.All(SqlFunctionCatalog.Names, name =>
        {
            Assert.True(SqlBuiltInDocCatalog.TryGet(name, SqlBuiltInKind.Function, out var doc), name);
            Assert.NotEqual(string.Empty, doc.Signature);
            Assert.True(doc.Summary.Length > 0, name);
            Assert.True(doc.Examples.Count > 0, name);
            Assert.StartsWith("https://learn.microsoft.com/", doc.DocsUrl, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Lib_Reader")]
    [InlineData("SELECT")]
    public void 不是內建名稱就不命中(string? name)
    {
        Assert.False(SqlBuiltInDocCatalog.TryGet(name, SqlBuiltInKind.Function, out _));
        Assert.False(SqlBuiltInDocCatalog.TryGet(name, SqlBuiltInKind.DataType, out _));
    }

    /// <summary>資源裡的名稱或種類打錯字時，那一筆會安靜地永遠貼不到任何名稱上。</summary>
    /// <remarks>
    /// 種類與名稱一起守：<c>YEAR</c> 在四份目錄裡可以有四個意思，種類寫錯的那一筆
    /// 不會查不到，而是貼到另一個意思上去。
    /// </remarks>
    [Fact]
    public void 資源裡的名稱與種類都對得回既有目錄()
    {
        var documented = SqlBuiltInDocCatalog.DocumentedNames;

        Assert.NotEmpty(documented);
        Assert.All(documented, name =>
        {
            Assert.True(SqlBuiltInDocCatalog.TryGetDocumentedKind(name, out var kind), name);
            Assert.True(SqlBuiltInDocCatalog.TryGet(name, kind, out var doc), name);
            Assert.Equal(kind, doc.Kind);
        });
    }

    /// <summary>
    /// 左括號是「這是不是一次呼叫」唯一分得開的依據，與自動大寫同一條規則。
    /// </summary>
    /// <remarks>
    /// 少了它，<c>SELECT year FROM dbo.Loan</c> 停在 <c>year</c> 上會冒出 <c>YEAR()</c>
    /// 的說明，而 <c>CREATE TABLE</c> 的 <c>TABLE</c> 會被說成資料表變數的型別——
    /// 兩個都是提示自己編出來的答案。那個 <c>TABLE</c> 屬於語句，答案是 CREATE TABLE 的說明。
    /// </remarks>
    [Theory]
    [InlineData("SELECT CONVERT(int, '1')", 8, true, "CONVERT")]
    [InlineData("SELECT CONVERT (int, '1')", 8, true, "CONVERT")]
    [InlineData("SELECT year FROM dbo.Loan", 8, false, null)]
    [InlineData("CREATE TABLE dbo.Loan (Id int)", 8, true, "CREATE TABLE")]
    [InlineData("DECLARE @t TABLE (Id int)", 12, true, "TABLE")]
    [InlineData("DECLARE @x nvarchar(20)", 12, true, "NVARCHAR")]
    [InlineData("DECLARE @x int", 12, true, "INT")]
    [InlineData("SELECT [CONVERT] FROM dbo.Loan", 9, false, null)]
    [InlineData("SELECT dbo.CONVERT(1)", 13, false, null)]
    public void 左括號決定名稱算不算一次呼叫(string text, int position, bool found, string? name)
    {
        var reference = SqlIdentifierScanner.FindAt(text, position);

        Assert.NotNull(reference);
        Assert.Equal(found, SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out _));

        if (found)
        {
            Assert.Equal(name, doc.Name);
        }
    }

    /// <summary>CONVERT 的 style 是使用者每次都要回頭查的東西，一定要在。</summary>
    [Fact]
    public void CONVERT帶得出兩張樣式對照表()
    {
        Assert.True(SqlBuiltInDocCatalog.TryGet("CONVERT", SqlBuiltInKind.Function, out var doc));

        Assert.True(doc.HasReferences);
        Assert.Equal(2, doc.References.Count);

        var dates = doc.References[0];
        Assert.Equal(3, dates.Columns.Count);
        Assert.Contains(dates.Rows, row => row[0] == "120");
        Assert.Contains(dates.Rows, row => row[0] == "126");
    }

    /// <summary>
    /// datepart 的名稱與說明只有 SqlArgumentCatalog 一份，對照表是由它組出來的。
    /// </summary>
    /// <remarks>
    /// 抄進資源的症狀是改了一邊另一邊沒改，而兩邊都看得見。
    /// </remarks>
    [Theory]
    [InlineData("DATEADD")]
    [InlineData("DATEDIFF")]
    [InlineData("DATEPART")]
    [InlineData("DATENAME")]
    public void 日期函式共用同一份datepart清單(string name)
    {
        Assert.True(SqlBuiltInDocCatalog.TryGet(name, SqlBuiltInKind.Function, out var doc));

        // datepart 一律排在第一個分頁；DATEPART 與 DATENAME 後面還跟著 DATEFIRST 那張。
        var table = doc.References[0];
        Assert.Equal(SqlArgumentCatalog.DateParts.Count, table.Rows.Count);
        Assert.Equal(SqlArgumentCatalog.DateParts[0].DisplayText, table.Rows[0][0]);
        Assert.Equal(SqlArgumentCatalog.DateParts[0].Description, table.Rows[0][1]);
    }

    /// <summary>
    /// 對照表的形狀要能畫得出來：欄數有上限，每一列的儲存格數與欄數一致。
    /// </summary>
    /// <remarks>
    /// 資料格的欄繫結到具名屬性（Cell1…Cell4），多一欄的資料畫不出來也複製不到；
    /// 列短於欄數則是資源少打一格，那一格由載入時補成空字串。
    /// </remarks>
    [Fact]
    public void 每張對照表都畫得出來()
    {
        var seen = 0;

        foreach (var name in SqlBuiltInDocCatalog.DocumentedNames)
        {
            if (!SqlBuiltInDocCatalog.TryGetDocumentedKind(name, out var kind) ||
                !SqlBuiltInDocCatalog.TryGet(name, kind, out var doc))
            {
                continue;
            }

            foreach (var table in doc.References)
            {
                seen++;
                Assert.NotEqual(string.Empty, table.Title);
                Assert.InRange(table.Columns.Count, 1, SqlBuiltInReference.MaximumColumns);
                Assert.NotEmpty(table.Rows);
                Assert.All(table.Rows, row => Assert.Equal(table.Columns.Count, row.Count));
            }
        }

        Assert.True(seen > 0);
    }

    /// <summary>引用的編號打錯字時，那一張表會安靜地不見。</summary>
    [Fact]
    public void 沒有引用到不存在的對照表()
    {
        Assert.True(SqlBuiltInDocCatalog.TryGet("FORMAT", SqlBuiltInKind.Function, out var format));
        Assert.Single(format.References);

        // TRY_CONVERT 與 CONVERT 引用同一組編號；其中一個打錯字時數量就會對不上。
        Assert.True(SqlBuiltInDocCatalog.TryGet("TRY_CONVERT", SqlBuiltInKind.Function, out var tryConvert));
        Assert.True(SqlBuiltInDocCatalog.TryGet("CONVERT", SqlBuiltInKind.Function, out var convert));
        Assert.Equal(convert.References.Count, tryConvert.References.Count);

        Assert.True(SqlBuiltInDocCatalog.TryGet("PATINDEX", SqlBuiltInKind.Function, out var patIndex));
        Assert.Single(patIndex.References);

        Assert.True(SqlBuiltInDocCatalog.TryGet("DATEPART", SqlBuiltInKind.Function, out var datePart));
        Assert.Equal(2, datePart.References.Count);

        Assert.True(SqlBuiltInDocCatalog.TryGet("OPENJSON", SqlBuiltInKind.Function, out var openJson));
        Assert.Equal(2, openJson.References.Count);
    }

    /// <summary>
    /// 提示與日期部分的一行說明只有 SqlArgumentCatalog 一份，全域變數只有
    /// SqlGlobalVariableCatalog 一份。
    /// </summary>
    /// <remarks>
    /// 抄進資源的症狀是改了一邊另一邊沒改，而清單與提示兩邊都看得見。
    /// </remarks>
    [Theory]
    [InlineData("NOLOCK", SqlBuiltInKind.TableHint)]
    [InlineData("nolock", SqlBuiltInKind.TableHint)]
    [InlineData("TABLOCK", SqlBuiltInKind.TableHint)]
    [InlineData("MAXDOP", SqlBuiltInKind.QueryHint)]
    [InlineData("RECOMPILE", SqlBuiltInKind.QueryHint)]
    [InlineData("ISO_WEEK", SqlBuiltInKind.DatePart)]
    [InlineData("@@ROWCOUNT", SqlBuiltInKind.GlobalVariable)]
    [InlineData("@@error", SqlBuiltInKind.GlobalVariable)]
    public void 提示與全域變數的說明沿用既有目錄(string name, SqlBuiltInKind kind)
    {
        Assert.True(SqlBuiltInDocCatalog.TryGet(name, kind, out var doc));

        Assert.Equal(name.ToUpperInvariant(), doc.Name);
        Assert.Equal(kind, doc.Kind);
        Assert.Equal(string.Empty, doc.Signature);
        Assert.Equal(Description(name, kind), doc.Summary);
    }

    /// <summary>種類不互退：位置已經把話說完了，答得出來只會是提示自己編的。</summary>
    [Theory]
    [InlineData("MAXDOP", SqlBuiltInKind.TableHint)]
    [InlineData("NOLOCK", SqlBuiltInKind.QueryHint)]
    [InlineData("NOLOCK", SqlBuiltInKind.DatePart)]
    [InlineData("@@ROWCOUNT", SqlBuiltInKind.DataType)]
    [InlineData("YEAR", SqlBuiltInKind.GlobalVariable)]
    public void 種類對不上就不命中(string name, SqlBuiltInKind kind)
    {
        Assert.False(SqlBuiltInDocCatalog.TryGet(name, kind, out _));
    }

    /// <summary>
    /// 提示與日期部分只在那幾個括號裡才算，全域變數則到哪裡都算。
    /// </summary>
    /// <remarks>
    /// 少了位置這一關，<c>SELECT NOLOCK FROM dbo.Loan</c> 的欄位會被說成資料表提示；
    /// <c>SELECT year FROM dbo.Loan</c> 則早就有左括號那一關擋著。
    /// </remarks>
    [Theory]
    [InlineData("SELECT * FROM dbo.Loan WITH (NOLOCK)", 32, "NOLOCK", SqlBuiltInKind.TableHint)]
    [InlineData("SELECT * FROM dbo.Loan WITH (ROWLOCK, XLOCK)", 38, "XLOCK", SqlBuiltInKind.TableHint)]
    [InlineData("SELECT * FROM dbo.Loan WITH (INDEX(1))", 30, "INDEX", SqlBuiltInKind.TableHint)]
    [InlineData("SELECT 1 OPTION (RECOMPILE)", 18, "RECOMPILE", SqlBuiltInKind.QueryHint)]
    [InlineData("SELECT 1 OPTION (MAXDOP 1)", 18, "MAXDOP", SqlBuiltInKind.QueryHint)]
    [InlineData("SELECT DATEADD(ISO_WEEK, 1, @d)", 16, "ISO_WEEK", SqlBuiltInKind.DatePart)]
    [InlineData("SELECT DATEDIFF(DAY, a, b) FROM dbo.Loan", 17, "DAY", SqlBuiltInKind.DatePart)]
    [InlineData("SELECT @@ROWCOUNT", 9, "@@ROWCOUNT", SqlBuiltInKind.GlobalVariable)]
    [InlineData("IF @@ERROR <> 0 RETURN", 4, "@@ERROR", SqlBuiltInKind.GlobalVariable)]
    public void 位置決定提示與日期部分算不算數(
        string text,
        int position,
        string name,
        SqlBuiltInKind kind)
    {
        var reference = SqlIdentifierScanner.FindAt(text, position);

        Assert.NotNull(reference);
        Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out _));
        Assert.Equal(name, doc.Name);
        Assert.Equal(kind, doc.Kind);
    }

    [Theory]
    [InlineData("SELECT NOLOCK FROM dbo.Loan", 8)]
    [InlineData("SELECT MAXDOP FROM dbo.Loan", 8)]
    [InlineData("SELECT Loan.NOLOCK FROM dbo.Loan", 14)]
    [InlineData("SELECT * FROM dbo.Loan WITH ([NOLOCK])", 32)]
    [InlineData("SELECT DATEADD(DAY, ISO_WEEK, @d)", 22)]
    public void 括號外的提示名稱只是欄位名(string text, int position)
    {
        var reference = SqlIdentifierScanner.FindAt(text, position);

        Assert.NotNull(reference);
        Assert.False(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out _, out _));
    }

    /// <summary>
    /// 日期部分本身帶得出那張 datepart 對照表。
    /// </summary>
    /// <remarks>
    /// 停在 <c>ISO_WEEK</c> 上要問的正是「還有哪些值可以填」，而那張表日期函式已經
    /// 在用了——它由 SqlArgumentCatalog 組出來，不是資源裡的第二份。
    /// </remarks>
    [Fact]
    public void 日期部分帶得出同一張對照表()
    {
        Assert.True(SqlBuiltInDocCatalog.TryGet("ISO_WEEK", SqlBuiltInKind.DatePart, out var part));
        Assert.True(SqlBuiltInDocCatalog.TryGet("DATEADD", SqlBuiltInKind.Function, out var function));

        var table = Assert.Single(part.References);
        Assert.Equal(SqlArgumentCatalog.DateParts.Count, table.Rows.Count);
        Assert.Equal(Assert.Single(function.References).Title, table.Title);
    }

    /// <summary>
    /// ODBC <c>{fn EXTRACT(</c> 與 <c>{fn TIMESTAMPADD(</c> 的第一個引數：一行說明借日期部分，
    /// 對照表只列那一格收的值，不附 15 個 datepart 的那張。
    /// </summary>
    [Theory]
    [InlineData("SELECT {fn EXTRACT(HOUR FROM d)}", 20, "HOUR", "HOUR", "extract_field", 6)]
    [InlineData("SELECT {fn extract(second FROM d)}", 20, "SECOND", "SECOND", "extract_field", 6)]
    [InlineData("SELECT {fn TIMESTAMPADD(SQL_TSI_FRAC_SECOND, 1, d)}", 26, "SQL_TSI_FRAC_SECOND", "NANOSECOND", "interval", 9)]
    [InlineData("SELECT {fn TIMESTAMPDIFF(SQL_TSI_DAY, a, b)}", 27, "SQL_TSI_DAY", "DAY", "interval", 9)]
    public void ODBC日期部分帶得出那一格的對照表(
        string text,
        int position,
        string name,
        string datePart,
        string parameter,
        int rows)
    {
        var reference = SqlIdentifierScanner.FindAt(text, position);

        Assert.NotNull(reference);
        Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out var span));
        Assert.Equal(name, doc.Name);
        Assert.Equal(SqlBuiltInKind.DatePart, doc.Kind);
        Assert.Equal(SqlArgumentCatalog.DateParts.Single(item => item.DisplayText == datePart).Description, doc.Summary);
        Assert.Equal(reference!.Span, span);

        var table = Assert.Single(doc.References);
        Assert.Equal(rows, table.Rows.Count);
        Assert.StartsWith(parameter, table.Title, StringComparison.Ordinal);
    }

    /// <summary>ODBC 不收的日期部分、離開第一個引數的值都不算。</summary>
    [Theory]
    [InlineData("SELECT {fn EXTRACT(QUARTER FROM d)}", 20)]
    [InlineData("SELECT {fn TIMESTAMPADD(HOUR, 1, d)}", 26)]
    [InlineData("SELECT {fn TIMESTAMPADD(SQL_TSI_DAY, SQL_TSI_DAY, d)}", 40)]
    [InlineData("SELECT SQL_TSI_DAY FROM dbo.Loan", 9)]
    public void ODBC不收的日期部分沒有說明(string text, int position)
    {
        var reference = SqlIdentifierScanner.FindAt(text, position);

        Assert.NotNull(reference);
        Assert.False(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out _, out _));
    }

    /// <summary>
    /// 提示沒有對照表；還沒寫範例的那些只剩一行說明，開了視窗也只有一個標題。
    /// </summary>
    /// <remarks>
    /// 寫過範例的那幾個仍開得起浮動視窗，裡面只有範例那一頁——Ctrl+F12 與提示裡
    /// 那一行連結問的都是「有沒有值得一個視窗的東西」。
    /// </remarks>
    [Fact]
    public void 提示沒有對照表()
    {
        Assert.True(SqlBuiltInDocCatalog.TryGet("NOLOCK", SqlBuiltInKind.TableHint, out var documented));

        Assert.False(documented.HasReferences);
        Assert.NotEmpty(documented.Examples);

        Assert.True(SqlBuiltInDocCatalog.TryGet("PAGLOCK", SqlBuiltInKind.TableHint, out var bare));

        Assert.False(bare.HasReferences);
        Assert.Empty(bare.Examples);
        Assert.NotEqual(string.Empty, bare.Summary);
    }

    /// <summary>寫過範例的提示與全域變數仍然只有一份說明——資源不寫第二份。</summary>
    /// <remarks>
    /// 這是最容易破的一條：補範例時順手把 summary 也填進去，兩份就從此各說各的。
    /// </remarks>
    [Theory]
    [InlineData("NOLOCK", SqlBuiltInKind.TableHint)]
    [InlineData("MAXDOP", SqlBuiltInKind.QueryHint)]
    [InlineData("@@ROWCOUNT", SqlBuiltInKind.GlobalVariable)]
    public void 補了範例也不會多出第二份說明(string name, SqlBuiltInKind kind)
    {
        Assert.True(SqlBuiltInDocCatalog.TryGet(name, kind, out var doc));

        Assert.NotEmpty(doc.Examples);
        Assert.Equal(Description(name, kind), doc.Summary);
        Assert.StartsWith("https://learn.microsoft.com/", doc.DocsUrl, StringComparison.Ordinal);
    }

    /// <summary>
    /// 多字提示停在哪一個字上都認得，範圍蓋住整串字；由長到短試，否則 OPTIMIZE FOR UNKNOWN
    /// 會被 OPTIMIZE FOR 接走。
    /// </summary>
    /// <remarks>
    /// 那兩個提示說的是相反的事：一個指定假設的參數值，另一個正是不看實際參數。
    /// </remarks>
    [Theory]
    [InlineData("SELECT 1 OPTION (OPTIMIZE FOR UNKNOWN)", "OPTIMIZE", "OPTIMIZE FOR UNKNOWN")]
    [InlineData("SELECT 1 OPTION (OPTIMIZE FOR UNKNOWN)", "FOR", "OPTIMIZE FOR UNKNOWN")]
    [InlineData("SELECT 1 OPTION (OPTIMIZE FOR UNKNOWN)", "UNKNOWN", "OPTIMIZE FOR UNKNOWN")]
    [InlineData("SELECT 1 OPTION (OPTIMIZE FOR (@p = 1))", "FOR", "OPTIMIZE FOR")]
    [InlineData("SELECT 1 OPTION (FORCE ORDER)", "ORDER", "FORCE ORDER")]
    [InlineData("SELECT 1 OPTION (MAXDOP 1, MERGE JOIN)", "JOIN", "MERGE JOIN")]
    public void 多字提示停在任何一個詞上都認得出來(string text, string word, string name)
    {
        var reference = SqlIdentifierScanner.FindAt(text, text.IndexOf(word, text.IndexOf('('), StringComparison.Ordinal));

        Assert.NotNull(reference);
        Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out var span));
        Assert.Equal(name, doc.Name);
        Assert.Equal(SqlBuiltInKind.QueryHint, doc.Kind);
        Assert.Equal(name, text.Substring(span.Start, span.Length));
    }

    /// <summary>提示的字離開提示清單就只是欄位名或子句：ORDER BY 的 ORDER 不是 FORCE ORDER。</summary>
    [Theory]
    [InlineData("SELECT CopyNo FROM Loan ORDER BY CopyNo", "ORDER")]
    [InlineData("SELECT CopyNo FROM Loan l INNER MERGE JOIN Copy c ON c.CopyNo = l.CopyNo", "JOIN")]
    public void 提示清單以外的提示字不認(string text, string word)
    {
        var reference = SqlIdentifierScanner.FindAt(text, text.IndexOf(word, StringComparison.Ordinal));

        Assert.False(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out _) &&
            doc.Kind == SqlBuiltInKind.QueryHint);
    }

    /// <summary>我們自己寫的文案不該被自己的截斷邏輯砍掉。</summary>
    [Fact]
    public void 說明與範例都排得下()
    {
        Assert.All(SqlBuiltInDocCatalog.DocumentedNames, name =>
        {
            Assert.True(SqlBuiltInDocCatalog.TryGetDocumentedKind(name, out var kind), name);
            Assert.True(SqlBuiltInDocCatalog.TryGet(name, kind, out var doc), name);
            Assert.True(doc.Summary.Length <= MaximumSummaryLength, $"{name}：{doc.Summary.Length}");
            Assert.DoesNotContain('\n', doc.Summary);

            for (var i = 0; i < doc.Examples.Count; i++)
            {
                var example = doc.Examples[i];

                if (i == 0)
                {
                    Assert.True(example.Sql.Length <= MaximumExampleLength, $"{name}／{example.Id}：{example.Sql.Length}");
                    Assert.DoesNotContain('\n', example.Sql);
                }
                else
                {
                    var lineCount = example.Sql.Split('\n').Length;
                    Assert.True(lineCount <= MaximumExampleLinesAfterFirst, $"{name}／{example.Id}：{lineCount}");
                }
            }
        });
    }

    /// <summary>
    /// 併進來的三份目錄同樣不該被截斷——它們的說明本來只出現在清單右側。
    /// </summary>
    /// <remarks>
    /// 提示視窗與清單的可用寬度不同，一行說明搬過來時是這裡先看得出來太長。
    /// </remarks>
    [Fact]
    public void 提示與全域變數的說明也排得下()
    {
        foreach (var suggestion in SqlGlobalVariableCatalog.All)
        {
            Assert.True(
                suggestion.Description.Length <= MaximumSummaryLength,
                $"{suggestion.DisplayText}：{suggestion.Description.Length}");
        }

        foreach (var suggestion in SqlArgumentCatalog.TableHints)
        {
            Assert.True(
                suggestion.Description.Length <= MaximumSummaryLength,
                $"{suggestion.DisplayText}：{suggestion.Description.Length}");
        }

        foreach (var suggestion in SqlArgumentCatalog.QueryHints)
        {
            Assert.True(
                suggestion.Description.Length <= MaximumSummaryLength,
                $"{suggestion.DisplayText}：{suggestion.Description.Length}");
        }

        foreach (var suggestion in SqlArgumentCatalog.DateParts)
        {
            Assert.True(
                suggestion.Description.Length <= MaximumSummaryLength,
                $"{suggestion.DisplayText}：{suggestion.Description.Length}");
        }
    }

    private static string Description(string name, SqlBuiltInKind kind)
    {
        var found = kind == SqlBuiltInKind.GlobalVariable
            ? SqlGlobalVariableCatalog.TryGetDescription(name, out var description)
            : SqlArgumentCatalog.TryGetDescription(name, kind, out description);

        Assert.True(found, name);
        return description;
    }

    private static SqlLanguage English => SqlLanguage.Find("en")!;

    [Fact]
    public void 英文介面的內建說明取自覆蓋檔()
    {
        SqlBuiltInDoc doc;
        SqlBuiltInDoc chooseEn;

        using (SqlText.Use(English))
        {
            Assert.True(SqlBuiltInDocCatalog.TryGet("CONVERT", SqlBuiltInKind.Function, out doc));
            Assert.Equal("Convert type; style formats dates/numbers; type goes first", doc.Summary);
            Assert.Equal("style (date and time)", doc.References[0].Title);
            Assert.Equal("Built-in function", SqlBuiltInKind.Function.GetDisplayName());

            Assert.True(SqlBuiltInDocCatalog.TryGet("CHOOSE", SqlBuiltInKind.Function, out chooseEn));
        }

        Assert.True(SqlBuiltInDocCatalog.TryGet("CONVERT", SqlBuiltInKind.Function, out var source));
        Assert.Equal("內建函式", SqlBuiltInKind.Function.GetDisplayName());
        Assert.NotEqual("Convert type; style formats dates/numbers; type goes first", source.Summary);

        // 不綁住範例的實際文字（那是內容分支的事）：挑一筆範例本來就含中文字面值的（CHOOSE），
        // 只驗證覆蓋檔真的生效——英文版跟中文版不同，且不含中日韓字元。
        Assert.True(SqlBuiltInDocCatalog.TryGet("CHOOSE", SqlBuiltInKind.Function, out var chooseZh));
        Assert.NotEqual(chooseZh.Examples[0].Sql, chooseEn.Examples[0].Sql);
        Assert.DoesNotContain(chooseEn.Examples[0].Sql, ch => ch >= '\u4e00' && ch <= '\u9fff');
        Assert.DoesNotContain(chooseEn.Examples[0].Title, ch => ch >= '\u4e00' && ch <= '\u9fff');
    }

    [Fact]
    public void 英文介面的目錄說明與datepart對照表跟著換()
    {
        using (SqlText.Use(English))
        {
            Assert.True(SqlDataTypeCatalog.TryGetDescription("int", out var type));
            Assert.Equal("Integer (4 bytes)", type);
            Assert.Equal("Integer (4 bytes)", SqlDataTypeCatalog.All.Single(item => item.DisplayText == "INT").Description);
            Assert.True(SqlGlobalVariableCatalog.TryGetDescription("@@ROWCOUNT", out var variable));
            Assert.Equal("Number of rows affected by last statement", variable);
            Assert.Equal("Skip locked rows", SqlArgumentCatalog.TableHints.Single(item => item.DisplayText == "READPAST").Description);

            Assert.True(SqlBuiltInDocCatalog.TryGet("YEAR", SqlBuiltInKind.DatePart, out var part));
            Assert.Equal("Year", part.Summary);
            Assert.Equal(new[] { "Name", "Description" }, part.References[0].Columns);
            Assert.Equal("datepart names", part.References[0].Title);

            var text = "SELECT {fn EXTRACT(HOUR FROM d)}";
            Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), SqlIdentifierScanner.FindAt(text, 20), out var field, out _));
            Assert.Equal("extract_field names", Assert.Single(field.References).Title);
        }

        Assert.Equal("整數（4 位元組）", SqlDataTypeCatalog.All.Single(item => item.DisplayText == "INT").Description);
    }

    /// <summary>英文比中文長，但提示視窗的截斷上限不分語言；自己寫的說明不該被自己截斷。</summary>
    [Fact]
    public void 英文說明與範例同樣排得下()
    {
        using (SqlText.Use(English))
        {
            foreach (var name in SqlBuiltInDocCatalog.DocumentedNames)
            {
                Assert.True(SqlBuiltInDocCatalog.TryGetDocumentedKind(name, out var kind), name);
                Assert.True(SqlBuiltInDocCatalog.TryGet(name, kind, out var doc), name);
                Assert.True(doc.Summary.Length <= MaximumSummaryLength, $"{name}: {doc.Summary.Length}");

                for (var i = 0; i < doc.Examples.Count; i++)
                {
                    var example = doc.Examples[i];

                    if (i == 0)
                    {
                        Assert.True(
                            example.Sql.Length <= MaximumExampleLength,
                            $"{name}/{example.Id}: {example.Sql.Length}");
                    }
                    else
                    {
                        var lineCount = example.Sql.Split('\n').Length;
                        Assert.True(
                            lineCount <= MaximumExampleLinesAfterFirst,
                            $"{name}/{example.Id}: {lineCount}");
                    }
                }
            }

            var catalogs = SqlGlobalVariableCatalog.All
                .Concat(SqlArgumentCatalog.TableHints)
                .Concat(SqlArgumentCatalog.QueryHints)
                .Concat(SqlArgumentCatalog.DateParts)
                .Concat(SqlDataTypeCatalog.All)
                .Concat(SqlInstanceList.All.SelectMany(list => list.Defaults));

            foreach (var suggestion in catalogs)
            {
                Assert.True(
                    suggestion.Description.Length <= MaximumSummaryLength,
                    $"{suggestion.DisplayText}: {suggestion.Description.Length}");
            }
        }
    }

    /// <summary>
    /// 系統程序與語句的資料還沒寫（stage 3），這裡疊一份測試專用的假資料，
    /// 不寫進正式 JSON——見 <see cref="SqlBuiltInDocCatalog.UseTestEntries"/>。
    /// </summary>
    private const string SystemProcedureTestDocs = """
        [
          {
            "name": "sp_executesql",
            "kind": "systemProcedure",
            "summary": "執行一段參數化的動態 SQL。",
            "signature": "sp_executesql @stmt, @params, ..."
          },
          {
            "name": "sp_help",
            "kind": "systemProcedure",
            "summary": "列出物件的結構描述資訊。",
            "signature": "sp_help [ @objname ]"
          }
        ]
        """;

    /// <summary>
    /// 用 <c>aliases</c> 驗證 EXEC／EXECUTE 共用同一份內容；MERGE、BULK INSERT 各自一筆；
    /// CREATE INDEX 的修飾字組合也是別名。
    /// </summary>
    private const string StatementTestDocs = """
        [
          {
            "name": "EXEC",
            "kind": "statement",
            "summary": "呼叫預存程序或執行動態 SQL。",
            "signature": "EXEC [ @return_status = ] procedure [ arguments ]",
            "aliases": ["EXECUTE"]
          },
          {
            "name": "MERGE",
            "kind": "statement",
            "summary": "依條件同時做新增、更新與刪除。",
            "signature": "MERGE target USING source ON ..."
          },
          {
            "name": "BULK INSERT",
            "kind": "statement",
            "summary": "把檔案內容整批載入資料表。",
            "signature": "BULK INSERT target FROM 'file'"
          },
          {
            "name": "CREATE INDEX",
            "kind": "statement",
            "summary": "建立索引。",
            "signature": "CREATE [ UNIQUE ] [ NONCLUSTERED ] INDEX name ON table ( column )",
            "aliases": ["CREATE UNIQUE INDEX", "CREATE UNIQUE NONCLUSTERED INDEX"]
          }
        ]
        """;

    /// <summary>
    /// 系統程序的限定字只認空、<c>sys</c>、<c>master.sys</c>、<c>master..</c>；
    /// 方括號寫法一樣認，<c>dbo.sp_x</c> 這種不算。
    /// </summary>
    [Theory]
    [InlineData("EXEC sys.sp_executesql N'SELECT 1'", "sp_executesql", true)]
    [InlineData("EXEC [sys].[sp_executesql] N'SELECT 1'", "sp_executesql", true)]
    [InlineData("EXEC master.sys.sp_help 'dbo.Lib_Reader'", "sp_help", true)]
    [InlineData("EXEC master..sp_help 'dbo.Lib_Reader'", "sp_help", true)]
    [InlineData("EXEC dbo.sp_executesql N'SELECT 1'", "sp_executesql", false)]
    public void 系統程序限定字決定認不認得(string text, string name, bool found)
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(SystemProcedureTestDocs);

        var position = text.IndexOf(name, StringComparison.OrdinalIgnoreCase);
        var reference = SqlIdentifierScanner.FindAt(text, position);

        Assert.NotNull(reference);
        Assert.Equal(found, SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out _));

        if (found)
        {
            Assert.Equal(name.ToUpperInvariant(), doc.Name);
            Assert.Equal(SqlBuiltInKind.SystemProcedure, doc.Kind);
        }
    }

    /// <summary>
    /// 未限定的系統程序名稱位置不限：EXEC 之後、<c>INSERT … EXEC</c> 之後、
    /// 批次第一句都認得出來。
    /// </summary>
    [Theory]
    [InlineData("EXEC sp_executesql N'SELECT 1'")]
    [InlineData("INSERT #t EXEC sp_executesql N'SELECT 1'")]
    [InlineData("sp_executesql N'SELECT 1'")]
    public void 系統程序未限定時位置不限(string text)
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(SystemProcedureTestDocs);

        var position = text.IndexOf("sp_executesql", StringComparison.OrdinalIgnoreCase);
        var reference = SqlIdentifierScanner.FindAt(text, position);

        Assert.NotNull(reference);
        Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out _));
        Assert.Equal(SqlBuiltInKind.SystemProcedure, doc.Kind);
    }

    /// <summary>語句開頭的 EXEC／EXECUTE／MERGE 認得出來；EXEC 的別名 EXECUTE 走同一份資料。</summary>
    [Theory]
    [InlineData("EXEC dbo.Lib_GetReader")]
    [InlineData("EXECUTE dbo.Lib_GetReader")]
    [InlineData("MERGE INTO Lib_Tag AS t USING Lib_TagStage AS s ON t.Id = s.Id;")]
    public void 語句開頭的關鍵字認得出來(string text)
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(StatementTestDocs);

        var reference = SqlIdentifierScanner.FindAt(text, 0);

        Assert.NotNull(reference);
        Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out _));
        Assert.Equal(SqlBuiltInKind.Statement, doc.Kind);
    }

    /// <summary>EXEC 與別名 EXECUTE 是同一份說明，不是各寫一份。</summary>
    [Fact]
    public void EXEC別名EXECUTE共用同一份內容()
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(StatementTestDocs);

        Assert.True(SqlBuiltInDocCatalog.TryGet("EXEC", SqlBuiltInKind.Statement, out var exec));
        Assert.True(SqlBuiltInDocCatalog.TryGet("EXECUTE", SqlBuiltInKind.Statement, out var execute));

        Assert.Equal(exec.Summary, execute.Summary);
        Assert.Equal(exec.Signature, execute.Signature);
    }

    /// <summary>多字寫法只認第一個詞、由長到短試，BULK INSERT 在語句開頭一樣認得出來。</summary>
    [Fact]
    public void BulkInsert多字語句在語句開頭認得出來()
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(StatementTestDocs);

        const string text = "BULK INSERT Lib_Tag FROM 'C:\\tags.csv'";
        var reference = SqlIdentifierScanner.FindAt(text, 0);

        Assert.NotNull(reference);
        Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out _));
        Assert.Equal("BULK INSERT", doc.Name);
        Assert.Equal(SqlBuiltInKind.Statement, doc.Kind);
    }

    /// <summary>
    /// 停在一句開頭那串字的任何一個字上都認得，名稱取對得上的最長那一段。
    /// </summary>
    /// <remarks>
    /// 以前只認第一個詞：停在 <c>BULK INSERT</c> 的 <c>INSERT</c> 上什麼都沒有，
    /// 而建議清單上選到的正是那個字。修飾字的組合是資料裡的別名，不是另一份名單。
    /// </remarks>
    [Theory]
    [InlineData("BULK INSERT Lib_Tag FROM 'C:\\tags.csv'", "INSERT", "BULK INSERT")]
    [InlineData("CREATE INDEX IX_CopyNo ON Loan (CopyNo)", "CREATE", "CREATE INDEX")]
    [InlineData("CREATE INDEX IX_CopyNo ON Loan (CopyNo)", "INDEX", "CREATE INDEX")]
    [InlineData("CREATE UNIQUE NONCLUSTERED INDEX IX_CopyNo ON Loan (CopyNo)", "NONCLUSTERED", "CREATE UNIQUE NONCLUSTERED INDEX")]
    [InlineData("SELECT 1\nCREATE UNIQUE INDEX IX_CopyNo ON Loan (CopyNo)", "UNIQUE", "CREATE UNIQUE INDEX")]
    public void 語句開頭那串字都認得出語句(string text, string word, string expected)
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(StatementTestDocs);

        var reference = SqlIdentifierScanner.FindAt(text, text.IndexOf(word, StringComparison.Ordinal));

        Assert.NotNull(reference);
        Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out var span));
        Assert.Equal(expected, doc.Name);
        Assert.Equal(SqlBuiltInKind.Statement, doc.Kind);
        Assert.Equal(expected, text.Substring(span.Start, span.Length));
    }

    /// <summary>那串字在名稱處斷掉；對上的名稱沒蓋到的字也不算。</summary>
    [Theory]
    [InlineData("ALTER TABLE Loan MERGE", "MERGE")]
    [InlineData("CREATE UNIQUE CLUSTERED COLUMNSTORE INDEX IX ON Loan", "UNIQUE")]
    [InlineData("CREATE INDEX IX_CopyNo ON Loan (CopyNo)", "ON")]
    public void 語句開頭那串字以外不認(string text, string word)
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(StatementTestDocs);

        var reference = SqlIdentifierScanner.FindAt(text, text.IndexOf(word, StringComparison.Ordinal));

        Assert.NotNull(reference);
        Assert.False(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out _, out _));
    }

    /// <summary>
    /// 建議清單的關鍵字候選與停留提示同一條規則：接在游標前的文字後面再問。
    /// </summary>
    /// <remarks>
    /// 只比名稱的症狀是 <c>ALTER TABLE Loan </c> 之後選到 <c>MERGE</c> 按向右鍵，開出 MERGE 陳述式的說明。
    /// </remarks>
    [Theory]
    [InlineData("", "MERGE", "MERGE")]
    [InlineData("SELECT * FROM Loan\n", "MERGE", "MERGE")]
    [InlineData("CREATE ", "INDEX", "CREATE INDEX")]
    [InlineData("CREATE UNIQUE ", "INDEX", "CREATE UNIQUE INDEX")]
    [InlineData("INSERT #t ", "EXEC", "EXEC")]
    [InlineData("ALTER TABLE Loan ", "MERGE", null)]
    [InlineData("CREATE ", "UNIQUE", null)]
    [InlineData("CREATE PROCEDURE dbo.Lib_Proc\nWITH ", "EXECUTE", null)]
    [InlineData("SELECT ", "SELECT", null)]
    public void 關鍵字候選照位置對到語句說明(string before, string candidate, string? expected)
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(StatementTestDocs);

        var text = before + "|後面的文字不影響判斷";
        var found = SqlBuiltInDocCatalog.TryGetStatementFor(text, before.Length, candidate, out var doc);

        Assert.Equal(expected is not null, found);

        if (expected is not null)
        {
            Assert.Equal(expected, doc.Name);
        }

        // 記住答案的那一層問的是同一支，換一份清單才重算。
        var candidates = new SqlStatementCandidates(text, before.Length);
        Assert.Equal(found, candidates.TryGet(candidate, out _));
        Assert.Equal(found, candidates.TryGet(candidate.ToLowerInvariant(), out _));
    }

    /// <summary>
    /// <c>INSERT 目標 EXEC</c> 這一句本身不是以 EXEC 開頭，但 EXEC 一樣算數。
    /// 帶 <c>INTO</c> 與限定名稱的那一種單靠 <see cref="SqlStatementBoundaries.IsStatementHead"/>
    /// 認不出來，拿掉「前一格是不是 INSERT 目標」那一關就是第二筆失敗。
    /// </summary>
    [Theory]
    [InlineData("INSERT #t EXEC sp_executesql N'SELECT 1'")]
    [InlineData("INSERT INTO dbo.Lib_Tag EXEC sp_executesql N'SELECT 1'")]
    [InlineData("INSERT #t (TagId, TagName) EXEC sp_executesql N'SELECT 1'")]
    [InlineData("INSERT #t\nEXEC sp_executesql N'SELECT 1'")]
    public void INSERT目標之後的EXEC算數(string text)
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(StatementTestDocs);

        var position = text.IndexOf("EXEC", StringComparison.Ordinal);
        var reference = SqlIdentifierScanner.FindAt(text, position);

        Assert.NotNull(reference);
        Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out _));
        Assert.Equal(SqlBuiltInKind.Statement, doc.Kind);
    }

    /// <summary><c>EXECUTE AS</c> 是切換執行身分的敘述，不是呼叫程序的 EXEC。</summary>
    [Theory]
    [InlineData("EXECUTE AS USER = 'dbo'")]
    [InlineData("CREATE PROCEDURE dbo.Lib_Proc\nWITH EXECUTE AS OWNER\nAS\nSELECT 1")]
    public void EXECUTE_AS不是EXEC語句(string text)
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(StatementTestDocs);

        var position = text.IndexOf("EXECUTE", StringComparison.Ordinal);
        var reference = SqlIdentifierScanner.FindAt(text, position);

        Assert.NotNull(reference);
        Assert.False(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out _, out _));
    }

    /// <summary>語句中間、不是語句開頭的位置不認：<c>AND EXEC</c> 的 EXEC 只是接在述詞後面。</summary>
    [Fact]
    public void 語句中間不是語句開頭的位置不認()
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(StatementTestDocs);

        const string text = "SELECT * FROM Lib_Reader WHERE 1 = 1 AND EXEC = 1";
        var position = text.IndexOf("EXEC", StringComparison.Ordinal);
        var reference = SqlIdentifierScanner.FindAt(text, position);

        Assert.NotNull(reference);
        Assert.False(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out _, out _));
    }

    /// <summary>
    /// 資源裡的語句在一句開頭認得：換行、區塊裡、IF 的主體與模組的 AS 之後都算開頭。
    /// </summary>
    /// <remarks>
    /// 問的是資源本身而不是測試資料：<c>BEGIN</c>、<c>SET</c>、<c>END</c> 算不算一句的開頭要看位置分析，
    /// 名稱或別名寫錯的症狀則是那一筆安靜地永遠對不上。
    /// </remarks>
    [Theory]
    [InlineData("ALTER TABLE Loan ADD DueDate date NULL", "TABLE", "ALTER TABLE")]
    [InlineData("SELECT 1\nALTER TABLE Loan DROP COLUMN DueDate", "ALTER", "ALTER TABLE")]
    [InlineData("BEGIN TRY\n    SELECT 1\nEND TRY\nBEGIN CATCH\n    THROW;\nEND CATCH", "TRY", "BEGIN TRY")]
    [InlineData("BEGIN TRY\n    SELECT 1\nEND TRY\nBEGIN CATCH\n    THROW;\nEND CATCH", "CATCH", "BEGIN CATCH")]
    [InlineData("BEGIN TRY\n    SELECT 1\nEND TRY", "END", "END TRY")]
    [InlineData("SELECT 1\nBEGIN TRANSACTION", "TRANSACTION", "BEGIN TRANSACTION")]
    [InlineData("BEGIN TRY\n    BEGIN TRAN\nEND TRY", "TRAN", "BEGIN TRAN")]
    [InlineData("UPDATE Loan SET CopyNo = 1\nCOMMIT", "COMMIT", "COMMIT")]
    [InlineData("IF @@TRANCOUNT > 0 ROLLBACK TRAN", "ROLLBACK", "ROLLBACK TRAN")]
    [InlineData("BEGIN TRAN\nSAVE TRANSACTION BeforeLoan", "SAVE", "SAVE TRANSACTION")]
    [InlineData("SET NOCOUNT ON\nSET XACT_ABORT ON", "XACT_ABORT", "SET XACT_ABORT")]
    [InlineData("CREATE PROCEDURE dbo.Lib_Proc AS\nSET NOCOUNT ON", "SET", "SET NOCOUNT")]
    [InlineData("SELECT 1\nSET TRANSACTION ISOLATION LEVEL SNAPSHOT", "ISOLATION", "SET TRANSACTION ISOLATION LEVEL")]
    [InlineData("CREATE TABLE #Loan (LoanId int)\nCREATE TABLE #Copy (CopyNo int)", "TABLE", "CREATE TABLE")]
    [InlineData("GO\nCREATE OR ALTER PROCEDURE dbo.Lib_Proc AS SELECT 1", "PROCEDURE", "CREATE OR ALTER PROCEDURE")]
    [InlineData("ALTER PROC dbo.Lib_Proc AS SELECT 1", "PROC", "ALTER PROC")]
    [InlineData("CREATE OR ALTER FUNCTION dbo.Lib_Double (@n int) RETURNS int", "OR", "CREATE OR ALTER FUNCTION")]
    [InlineData("CREATE VIEW dbo.Lib_BranchView AS SELECT 1 AS One", "VIEW", "CREATE VIEW")]
    [InlineData("CREATE TRIGGER dbo.Lib_TagInsert ON dbo.Lib_Tag AFTER INSERT AS\nSET NOCOUNT ON", "TRIGGER", "CREATE TRIGGER")]
    [InlineData("IF OBJECT_ID('tempdb..#Loan') IS NOT NULL\n    DROP TABLE #Loan", "DROP", "DROP TABLE")]
    [InlineData("DROP PROCEDURE IF EXISTS dbo.Lib_Proc", "PROCEDURE", "DROP PROCEDURE")]
    [InlineData("EXEC sys.sp_help\nTRUNCATE TABLE Loan", "TRUNCATE", "TRUNCATE TABLE")]
    [InlineData("SELECT 1\nDECLARE c CURSOR FOR SELECT CopyNo FROM Loan", "DECLARE", "DECLARE")]
    [InlineData("WHILE @@FETCH_STATUS = 0\nBEGIN\n    FETCH NEXT FROM c INTO @CopyNo\nEND", "NEXT", "FETCH NEXT")]
    [InlineData("ALTER INDEX ALL ON Loan REBUILD", "INDEX", "ALTER INDEX")]
    [InlineData("SELECT 1\nUPDATE STATISTICS Loan WITH FULLSCAN", "STATISTICS", "UPDATE STATISTICS")]
    [InlineData("CREATE STATISTICS st_CopyNo ON Loan (CopyNo)", "CREATE", "CREATE STATISTICS")]
    [InlineData("BACKUP LOG Lib_Db TO DISK = 'x.trn'", "LOG", "BACKUP LOG")]
    [InlineData("RESTORE FILELISTONLY FROM DISK = 'x.bak'", "RESTORE", "RESTORE FILELISTONLY")]
    [InlineData("GRANT SELECT ON Loan TO Lib_Reader\nDENY SELECT ON Loan TO Lib_Reader", "DENY", "DENY")]
    [InlineData("SELECT 1\nDBCC SHOW_STATISTICS ('Loan', IX_Loan)", "SHOW_STATISTICS", "DBCC SHOW_STATISTICS")]
    [InlineData("DBCC TRACESTATUS", "TRACESTATUS", "DBCC TRACESTATUS")]
    [InlineData("DBCC LOGINFO", "DBCC", "DBCC")]
    public void 資源裡的語句在句首認得(string text, string word, string expected)
    {
        var reference = SqlIdentifierScanner.FindAt(text, text.IndexOf(word, StringComparison.Ordinal));

        Assert.NotNull(reference);
        Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out _));
        Assert.Equal(SqlBuiltInKind.Statement, doc.Kind);
        Assert.Equal(expected, doc.Name);
    }

    /// <summary>
    /// 同一批字不在一句開頭、或開頭那串字對不上任何名稱時不是語句：
    /// <c>UPDATE … SET</c> 的 SET、<c>ALTER DATABASE … SET</c> 的選項、區塊的 BEGIN／END。
    /// </summary>
    [Theory]
    [InlineData("UPDATE Loan SET CopyNo = 1", "SET")]
    [InlineData("UPDATE Loan\nSET CopyNo = 1", "SET")]
    [InlineData("ALTER DATABASE Lib_Db SET RECOVERY SIMPLE", "SET")]
    [InlineData("ALTER TABLE Loan DROP COLUMN DueDate", "DROP")]
    [InlineData("IF 1 = 1\nBEGIN\n    SELECT 1\nEND", "BEGIN")]
    [InlineData("IF 1 = 1\nBEGIN\n    SELECT 1\nEND", "END")]
    [InlineData("SET NOCOUNT ON", "ON")]
    [InlineData("SELECT CopyNo FROM Loan WHERE CopyNo = 1 OR CopyNo = 2", "OR")]
    [InlineData("ALTER TABLE Loan DROP CONSTRAINT CK_Loan_Qty", "CONSTRAINT")]
    [InlineData("DECLARE @t TABLE (Id int)", "TABLE")]
    [InlineData("UPDATE Loan SET CopyNo = 1", "UPDATE")]
    [InlineData("SELECT CopyNo FROM Loan ORDER BY CopyNo OFFSET 0 ROWS FETCH NEXT 5 ROWS ONLY", "FETCH")]
    [InlineData("SELECT CopyNo FROM Loan ORDER BY CopyNo\nOFFSET 0 ROWS\nFETCH NEXT 5 ROWS ONLY", "FETCH")]
    [InlineData("ALTER DATABASE Lib_Db\nSET RECOVERY SIMPLE", "SET")]
    [InlineData("GRANT SELECT ON Loan TO Lib_Reader", "SELECT")]
    public void 資源裡的語句在句首以外不認(string text, string word)
    {
        var reference = SqlIdentifierScanner.FindAt(text, text.IndexOf(word, StringComparison.Ordinal));

        Assert.NotNull(reference);
        Assert.False(
            SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(text), reference, out var doc, out _) && doc.Kind == SqlBuiltInKind.Statement,
            word);
    }

    /// <summary>建議清單的關鍵字候選用資源本身問，與停留提示同一個答案。</summary>
    [Theory]
    [InlineData("SET ", "NOCOUNT", "SET NOCOUNT")]
    [InlineData("SET ", "TRANSACTION", "SET TRANSACTION")]
    [InlineData("BEGIN ", "TRY", "BEGIN TRY")]
    [InlineData("BEGIN TRY\n    SELECT 1\nEND TRY\nBEGIN ", "CATCH", "BEGIN CATCH")]
    [InlineData("SELECT 1\n", "COMMIT", "COMMIT")]
    [InlineData("", "BEGIN", null)]
    [InlineData("UPDATE Loan ", "SET", null)]
    [InlineData("CREATE ", "TABLE", "CREATE TABLE")]
    [InlineData("CREATE OR ALTER ", "VIEW", "CREATE OR ALTER VIEW")]
    [InlineData("ALTER TABLE Loan ", "DROP", null)]
    [InlineData("", "DECLARE", "DECLARE")]
    [InlineData("UPDATE ", "STATISTICS", "UPDATE STATISTICS")]
    [InlineData("DBCC ", "CHECKDB", "DBCC CHECKDB")]
    public void 資源裡的關鍵字候選照位置對到語句說明(string before, string candidate, string? expected)
    {
        var found = SqlBuiltInDocCatalog.TryGetStatementFor(before, before.Length, candidate, out var doc);

        Assert.Equal(expected is not null, found);

        if (expected is not null)
        {
            Assert.Equal(expected, doc.Name);
        }
    }

    /// <summary>
    /// 物件解析優先順序：函式維持在物件解析之後，系統程序搶在物件解析之前。
    /// </summary>
    /// <remarks>
    /// 順序規則唯一出處是 <see cref="SqlBuiltInKinds.PrecedesObjectResolution"/>；平台層的
    /// 接法在 <c>Ssms22/Editor/SqlBuiltInObjectResolution</c>（不在 Core，這裡只驗證
    /// <see cref="SqlBuiltInDocCatalog.TryGetAt"/> 認出的種類餵進那支規則會得到什麼答案）。
    /// </remarks>
    [Fact]
    public void 系統程序排在物件解析之前函式排在之後()
    {
        using var scope = SqlBuiltInDocCatalog.UseTestEntries(SystemProcedureTestDocs);

        const string functionText = "SELECT CONVERT(int, '1')";
        var functionPosition = functionText.IndexOf("CONVERT", StringComparison.Ordinal);
        var functionReference = SqlIdentifierScanner.FindAt(functionText, functionPosition);
        Assert.NotNull(functionReference);
        Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(functionText), functionReference, out var functionDoc, out _));
        Assert.False(functionDoc.Kind.PrecedesObjectResolution());

        const string procedureText = "EXEC sys.sp_executesql N'SELECT 1'";
        var procedurePosition = procedureText.IndexOf("sp_executesql", StringComparison.Ordinal);
        var procedureReference = SqlIdentifierScanner.FindAt(procedureText, procedurePosition);
        Assert.NotNull(procedureReference);
        Assert.True(SqlBuiltInDocCatalog.TryGetAt(new SqlScriptTokens(procedureText), procedureReference, out var procedureDoc, out _));
        Assert.Equal(SqlBuiltInKind.SystemProcedure, procedureDoc.Kind);
        Assert.True(procedureDoc.Kind.PrecedesObjectResolution());
    }
}
