using System.Linq;
using SqlAssist.Core.Completion;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Snippets;
using Xunit;

namespace SqlAssist.Core.Tests.Completion;

public sealed class SqlCompletionContextAnalyzerTests
{
    [Theory]
    [InlineData("SELECT * FROM ", CompletionTarget.DataSource)]
    [InlineData("SELECT * FROM Loans INNER JOIN ", CompletionTarget.DataSource)]
    [InlineData("SELECT (CopyNo) AS c FROM ", CompletionTarget.DataSource)]
    [InlineData("UPDATE l SET CopyNo = 1 FROM ", CompletionTarget.DataSource)]
    [InlineData("UPDATE ", CompletionTarget.DataSource)]
    [InlineData("CREATE SECURITY POLICY p ADD BLOCK PREDICATE dbo.f(a) ON dbo.Loan AFTER UPDATE ", CompletionTarget.ClauseKeyword)]
    [InlineData("INSERT INTO ", CompletionTarget.DataSource)]
    [InlineData("MERGE INTO ", CompletionTarget.DataSource)]
    [InlineData("MERGE INTO dbo.Loan AS target USING ", CompletionTarget.DataSource)]
    [InlineData("ALTER TABLE ", CompletionTarget.DataSource)]
    [InlineData("DROP TABLE ", CompletionTarget.DataSource)]
    [InlineData("DROP TABLE IF EXISTS ", CompletionTarget.DataSource)]
    [InlineData("DROP TABLE #a, ", CompletionTarget.DataSource)]
    [InlineData("DROP TABLE IF EXISTS dbo.a, LibArchive.dbo.b, ", CompletionTarget.DataSource)]
    [InlineData("DROP VIEW v1, ", CompletionTarget.View)]
    [InlineData("TRUNCATE TABLE ", CompletionTarget.DataSource)]
    [InlineData("UPDATE STATISTICS ", CompletionTarget.DataSource)]
    [InlineData("DROP STATISTICS ", CompletionTarget.DataSource)]
    [InlineData("EXEC dbo.usp_Copies WITH RESULT SETS (AS OBJECT ", CompletionTarget.DataSource)]
    [InlineData("EXEC dbo.usp_Copies WITH RESULT SETS ((CopyNo int), AS TYPE ", CompletionTarget.TableType)]
    [InlineData("DROP TRIGGER IF EXISTS ", CompletionTarget.Trigger)]
    [InlineData("ALTER PROCEDURE ", CompletionTarget.Procedure)]
    [InlineData("ALTER PROC ", CompletionTarget.Procedure)]
    [InlineData("ALTER FUNCTION ", CompletionTarget.Function)]
    [InlineData("ALTER VIEW ", CompletionTarget.View)]
    [InlineData("CREATE OR ALTER VIEW v", CompletionTarget.View)]
    [InlineData("ALTER TRIGGER ", CompletionTarget.Trigger)]
    [InlineData("DROP VIEW ", CompletionTarget.View)]
    [InlineData("DROP VIEW IF EXISTS ", CompletionTarget.View)]
    [InlineData("DROP PROCEDURE ", CompletionTarget.Procedure)]
    [InlineData("DROP PROC IF EXISTS ", CompletionTarget.Procedure)]
    [InlineData("DROP FUNCTION ", CompletionTarget.Function)]
    [InlineData("USE ", CompletionTarget.Database)]
    [InlineData("GO\nUSE ", CompletionTarget.Database)]
    [InlineData("SELECT 1\nUSE ", CompletionTarget.Database)]
    public void 依前導關鍵字決定建議目標(string textBeforeCaret, CompletionTarget expected)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.True(SqlCompletionPolicy.Participates(context, triggerAfterCharacters: 1));
        Assert.Equal(expected, context.Target);
    }

    /// <summary>統計資料寫在資料表底下：UPDATE STATISTICS 之後與 FROM 一樣列得出指令碼宣告的暫存資料表。</summary>
    [Theory]
    [InlineData("CREATE TABLE #Lib_Tmp (a int)\nUPDATE STATISTICS ")]
    [InlineData("CREATE TABLE #Lib_Tmp (a int)\nDROP STATISTICS ")]
    public void 統計資料的資料表那一格列得出暫存資料表(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret, textBeforeCaret.Length);

        Assert.Equal(CompletionTarget.DataSource, context.Target);
        Assert.Contains(context.ScriptSources, item => item.DisplayText == "#Lib_Tmp");
    }

    /// <summary>
    /// 名稱清單的逗號只在 DROP 回到同一格：其他動詞一次只有一個名稱，逗號之後不是那一種物件。
    /// </summary>
    [Theory]
    [InlineData("TRUNCATE TABLE a, ")]
    [InlineData("ALTER TABLE a, ")]
    public void 只有DROP的名稱清單接得了下一個(string textBeforeCaret)
    {
        Assert.NotEqual(CompletionTarget.DataSource, SqlCompletionContextAnalyzer.Analyze(textBeforeCaret).Target);
    }

    /// <summary>
    /// 第一層物件的名稱格由種類的字推出，與目錄物件同一條規則：認的是詞元，不是游標前兩個字面值。
    /// </summary>
    /// <remarks>
    /// 動詞與種類中間夾註解、換行一樣是同一格；限定字那一支問的是限定字之前的那一格。
    /// 意圖照動詞：ALTER 之後是改定義（展不展開由物件自己答），其餘只是引用名稱。
    /// 關鍵字起點落在動詞上：整句展開要從那裡蓋起。
    /// </remarks>
    [Theory]
    [InlineData("ALTER /* 改 */ PROCEDURE ", CompletionTarget.Procedure, CompletionIntent.AlterDefinition, "ALTER")]
    [InlineData("ALTER\r\n  -- 改\r\n  FUNCTION ", CompletionTarget.Function, CompletionIntent.AlterDefinition, "ALTER")]
    [InlineData("DROP /* 舊的 */ VIEW IF EXISTS ", CompletionTarget.View, CompletionIntent.Reference, "DROP")]
    [InlineData("TRUNCATE /* 清空 */ TABLE ", CompletionTarget.DataSource, CompletionIntent.Reference, "TRUNCATE")]
    [InlineData("DISABLE /* 停用 */ TRIGGER ", CompletionTarget.Trigger, CompletionIntent.Reference, "DISABLE")]
    [InlineData("ALTER TABLE dbo.Loan ENABLE TRIGGER ", CompletionTarget.Trigger, CompletionIntent.Reference, "ENABLE")]
    [InlineData("DROP /* 舊的 */ SEQUENCE ", CompletionTarget.Sequence, CompletionIntent.Reference, "DROP")]
    [InlineData("CREATE OR ALTER PROCEDURE ", CompletionTarget.Procedure, CompletionIntent.AlterDefinition, "ALTER")]
    [InlineData("ALTER /* 改 */ PROCEDURE dbo.", CompletionTarget.Procedure, CompletionIntent.AlterDefinition, "ALTER")]
    [InlineData("DROP PROC IF EXISTS dbo.", CompletionTarget.Procedure, CompletionIntent.Reference, "DROP")]
    [InlineData("TRUNCATE TABLE dbo.", CompletionTarget.DataSource, CompletionIntent.Reference, "TRUNCATE")]
    [InlineData("UPDATE /* 重算 */ STATISTICS dbo.", CompletionTarget.DataSource, CompletionIntent.Reference, "UPDATE")]
    [InlineData("DISABLE TRIGGER dbo.", CompletionTarget.Trigger, CompletionIntent.Reference, "DISABLE")]
    [InlineData("SELECT 1\nDROP /* x */ TABLE LibArchive.dbo.", CompletionTarget.DataSource, CompletionIntent.Reference, "DROP")]
    public void 第一層物件的名稱格由種類推出(
        string textBeforeCaret,
        CompletionTarget expectedTarget,
        CompletionIntent expectedIntent,
        string expectedKeyword)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.Equal(expectedTarget, context.Target);
        Assert.Equal(expectedIntent, context.Intent);
        Assert.True(context.TargetKeywordStart >= 0);
        Assert.Equal(expectedKeyword, textBeforeCaret.Substring(context.TargetKeywordStart, expectedKeyword.Length));
    }

    /// <summary>種類的字前面是 CREATE 的是新名字；不是名稱格片語的種類字不算。</summary>
    [Theory]
    [InlineData("CREATE PROCEDURE ")]
    [InlineData("CREATE /* 新的 */ TABLE ")]
    [InlineData("GRANT CREATE TABLE ")]
    [InlineData("GRANT VIEW ")]
    public void 不是既有物件的名稱格(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.NotEqual(CompletionTarget.DataSource, context.Target);
        Assert.NotEqual(CompletionTarget.Procedure, context.Target);
        Assert.Equal(CompletionIntent.Reference, context.Intent);
    }

    /// <summary>函式引數裡的 USE 不開始一句，接的是片語的 MODEL，不是資料庫。</summary>
    [Theory]
    [InlineData("SELECT AI_GENERATE_EMBEDDINGS(N'x' USE ")]
    [InlineData("SELECT AI_GENERATE_EMBEDDINGS(c.Title USE ")]
    public void 函式引數裡的USE不接資料庫(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.Equal(CompletionTarget.ClauseKeyword, context.Target);
        Assert.Equal(new[] { "MODEL" }, context.ClausePhrase!.Suggestions.Select(item => item.DisplayText));
    }

    /// <summary>
    /// 逗號之後仍然在同一個資料來源清單裡。
    /// </summary>
    /// <remarks>
    /// 前導關鍵字只認得游標前一、兩個詞元，而那裡只有一個逗號。判成
    /// <see cref="CompletionTarget.Any"/> 的症狀是空前綴時整個上下文不參與——
    /// <c>FROM dbo.T a, </c> 之後完全沒有清單，使用者要多打一個字才等到一份
    /// 還缺了暫存資料表與 CTE 的名單。
    /// </remarks>
    [Theory]
    [InlineData("SELECT * FROM dbo.T a, ")]
    [InlineData("SELECT * FROM dbo.T a,")]
    [InlineData("UPDATE a\r\nSET a.x = 1\r\nFROM dbo.T a, ")]
    [InlineData("SELECT * FROM (SELECT * FROM dbo.T a, ")]
    public void 逗號之後仍是資料來源(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.Equal(SqlCompletionSlot.Grammar, context.Slot);
        Assert.Equal(CompletionTarget.DataSource, context.Target);
    }

    /// <summary>
    /// 逗號之後的限定字是結構描述或資料庫，不是別名。
    /// </summary>
    /// <remarks>
    /// 目標留在 <see cref="CompletionTarget.Any"/> 的話，帶語句範圍的多載會拿
    /// <c>LibArchive</c> 去比對別名——而使用者才剛打下的那半個名稱本身就站在
    /// FROM 清單裡，於是比中了自己，清單改列一張不存在的資料表的欄位。
    /// 症狀是「點號之後沒有建議，再多打一個字才有」。
    /// </remarks>
    [Theory]
    [InlineData("SELECT * FROM dbo.T a, LibArchive.|")]
    [InlineData("SELECT * FROM dbo.T a, LibArchive.dbo.|")]
    public void 逗號之後的限定字不當成別名(string sqlWithCaret)
    {
        var input = SqlWithCaret.Parse(sqlWithCaret);
        var context = SqlCompletionContextAnalyzer.Analyze(input.Text, input.Caret);

        Assert.Equal(SqlCompletionSlot.Grammar, context.Slot);
        Assert.Equal(CompletionTarget.DataSource, context.Target);
        Assert.Null(context.ColumnSources);
        Assert.NotNull(context.QualifierPath);
    }

    /// <summary>
    /// <c>INSERT</c> 的資料行清單不是資料來源清單。
    /// </summary>
    /// <remarks>
    /// 位置分析找子句錨點時會穿過還沒關上的左括號，於是這裡的逗號也拿到資料來源
    /// 的位置。跟著把目標改成資料來源的話，<c>INSERT INTO T (a, </c> 會列出整個
    /// 資料庫的資料表，而那一格文法上只接得了 T 的資料行（見 <see cref="SqlColumnOwnerTests"/>）。
    /// </remarks>
    [Theory]
    [InlineData("INSERT INTO dbo.T (a, ")]
    [InlineData("INSERT INTO dbo.T (a, b, ")]
    public void INSERT的資料行清單不是資料來源(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.Equal(CompletionTarget.Any, context.Target);
        Assert.Equal("T", context.ColumnOwner?.ObjectName);
    }

    /// <summary>
    /// 沒有輸入前綴、也沒有可據以縮小範圍的前導關鍵字時不主動跳出清單，
    /// 否則按下空白鍵就會列出整個資料庫。
    /// </summary>
    [Theory]
    [InlineData("SELECT ")]
    [InlineData("WHERE ")]
    [InlineData("  ")]
    public void 既無前綴也無目標時不建議(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.False(SqlCompletionPolicy.Participates(context, triggerAfterCharacters: 1));
        Assert.Equal(CompletionTarget.Any, context.Target);
    }

    [Theory]
    [InlineData("ALTER PROCEDURE ", 0, "ALTER")]
    [InlineData("\r\nALTER PROCEDURE usp", 2, "ALTER")]
    [InlineData("SELECT * FROM ", 9, "FROM")]
    [InlineData("SELECT * FROM Loans INNER JOIN pub", 26, "JOIN")]
    public void 回報決定目標的關鍵字起點(string textBeforeCaret, int expectedStart, string expectedKeyword)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.Equal(expectedStart, context.TargetKeywordStart);
        Assert.Equal(
            expectedKeyword,
            textBeforeCaret.Substring(expectedStart, expectedKeyword.Length));
    }

    [Theory]
    [InlineData("EXEC ")]
    [InlineData("EXECUTE ")]
    [InlineData("exec usp")]
    public void EXEC之後只建議Procedure(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.Equal(SqlCompletionSlot.Grammar, context.Slot);
        Assert.Equal(CompletionTarget.Procedure, context.Target);
    }

    /// <summary>
    /// ALTER PROCEDURE 與 EXEC 後方都只顯示預存程序，但提交行為必須不同：
    /// 前者要放進完整定義，後者要組出一句具名傳值的呼叫。
    /// </summary>
    /// <remarks>
    /// INSERT INTO 與單獨的 INTO 也必須分開。<c>SELECT … INTO #tmp</c> 的 INTO 後面
    /// 是一個還不存在的新名稱，在那裡展開 INSERT 骨架會蓋掉使用者正在取的名字。
    /// </remarks>
    [Theory]
    [InlineData("ALTER PROCEDURE ", CompletionIntent.AlterDefinition)]
    [InlineData("ALTER FUNCTION ", CompletionIntent.AlterDefinition)]
    [InlineData("ALTER TRIGGER ", CompletionIntent.AlterDefinition)]
    [InlineData("ALTER VIEW ", CompletionIntent.AlterDefinition)]
    [InlineData("DROP VIEW ", CompletionIntent.Reference)]
    [InlineData("DROP PROCEDURE ", CompletionIntent.Reference)]
    [InlineData("DROP FUNCTION ", CompletionIntent.Reference)]
    [InlineData("EXEC ", CompletionIntent.ExecuteCall)]
    [InlineData("EXECUTE ", CompletionIntent.ExecuteCall)]
    [InlineData("exec usp", CompletionIntent.ExecuteCall)]
    [InlineData("EXEC @rc = ", CompletionIntent.ExecuteCall)]
    [InlineData("EXECUTE @rc = dbo.usp", CompletionIntent.ExecuteCall)]
    [InlineData("EXEC dbo.usp_Renew @days = ", CompletionIntent.Reference)]
    [InlineData("INSERT INTO ", CompletionIntent.InsertStatement)]
    [InlineData("insert into lo", CompletionIntent.InsertStatement)]
    [InlineData("SELECT * INTO ", CompletionIntent.Reference)]
    [InlineData("SELECT * FROM ", CompletionIntent.Reference)]
    [InlineData("DROP TRIGGER ", CompletionIntent.Reference)]
    [InlineData("SELECT pub", CompletionIntent.Reference)]
    public void 區分提交意圖(string textBeforeCaret, CompletionIntent expected)
    {
        Assert.Equal(expected, SqlCompletionContextAnalyzer.Analyze(textBeforeCaret).Intent);
    }

    /// <remarks>
    /// 提交時要換掉的是整句，起點必須是 INSERT 而不是 INTO——只從 INTO 開始換
    /// 會在編輯器裡留下一個孤零零的 INSERT。
    /// </remarks>
    [Fact]
    public void INSERT_INTO的關鍵字起點落在INSERT上()
    {
        var context = SqlCompletionContextAnalyzer.Analyze("  INSERT INTO ");

        Assert.Equal(2, context.TargetKeywordStart);
        Assert.Equal(CompletionTarget.DataSource, context.Target);
    }

    /// <remarks>展開從 EXEC 換起，接回傳值的 @rc = 由 SqlProcedureCallText.ReadCall 帶回去。</remarks>
    [Fact]
    public void 接回傳值的EXEC起點仍是EXEC()
    {
        var context = SqlCompletionContextAnalyzer.Analyze("  EXEC @rc = dbo.usp");

        Assert.Equal(2, context.TargetKeywordStart);
        Assert.Equal(CompletionTarget.Procedure, context.Target);
    }

    /// <remarks>
    /// EXEC 之後要列出 sp_executesql、sp_help 這些系統程序，而那份清單掛在
    /// WantsSystemObjects 上；提交行為換成 ExecuteCall 之後那個判斷仍然要成立。
    /// </remarks>
    [Theory]
    [InlineData("EXEC ", true)]
    [InlineData("EXEC @rc = ", true)]
    [InlineData("ALTER PROCEDURE ", false)]
    public void EXEC之後仍然要系統物件(string textBeforeCaret, bool expected)
    {
        Assert.Equal(expected, SqlCompletionContextAnalyzer.Analyze(textBeforeCaret).WantsSystemObjects);
    }

    [Fact]
    public void 沒有目標關鍵字時起點為負一()
    {
        Assert.Equal(-1, SqlCompletionContextAnalyzer.Analyze("SELECT pub").TargetKeywordStart);
    }

    [Fact]
    public void 取出目前輸入的前綴()
    {
        var context = SqlCompletionContextAnalyzer.Analyze("SELECT * FROM libr");

        Assert.Equal("libr", context.Prefix);
        Assert.Equal(14, context.TokenStart);
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.", "dbo")]
    [InlineData("SELECT * FROM [dbo].", "dbo")]
    [InlineData("SELECT * FROM [sales].", "sales")]
    public void 解析Schema限定字(string textBeforeCaret, string expected)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.Equal(SqlCompletionSlot.Grammar, context.Slot);
        Assert.Equal(expected, context.Qualifier);
        Assert.Equal(CompletionTarget.DataSource, context.Target);
    }

    [Theory]
    [InlineData("-- 註解 publ")]
    [InlineData("/* publ")]
    [InlineData("SELECT 'publ")]
    [InlineData("SELECT \"publ")]
    public void 字串與註解內不建議(string textBeforeCaret)
    {
        Assert.Equal(SqlCompletionSlot.Inert, SqlCompletionContextAnalyzer.Analyze(textBeforeCaret).Slot);
    }

    [Fact]
    public void 字串結束後恢復建議()
    {
        var context = SqlCompletionContextAnalyzer.Analyze("SELECT 'a' FROM publ");

        Assert.Equal(SqlCompletionSlot.Grammar, context.Slot);
        Assert.Equal("publ", context.Prefix);
    }

    /// <summary>
    /// 註解的最後一個字不是程式碼：句點不是限定字，數字不是數值，字不是關鍵字。
    /// </summary>
    /// <remarks>
    /// 讀原文尾巴的話，<c>-- Uses Lib_Reader.</c> 下一行打的字成了點號之後的名稱，
    /// 關鍵字全被目標過濾擋掉。區塊註解以 <c>*/</c> 結尾，從來沒有這個問題。
    /// </remarks>
    [Theory]
    [InlineData("-- Uses Lib_Reader.\nS")]
    [InlineData("SELECT 1\n-- next step.\nS")]
    [InlineData("SELECT CopyNo -- the copy.\nF")]
    [InlineData("-- version 1.\nS")]
    [InlineData("-- @rows.\nS")]
    public void 行註解結尾的句點不是限定字(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.Equal(SqlCompletionSlot.Grammar, context.Slot);
        Assert.Null(context.QualifierPath);
        Assert.Equal(CompletionTarget.Any, context.Target);
    }

    [Fact]
    public void 行註解結尾的關鍵字不決定目標()
    {
        var context = SqlCompletionContextAnalyzer.Analyze("SELECT CopyNo -- FROM\nx");

        Assert.NotEqual(CompletionTarget.DataSource, context.Target);
        Assert.Equal(-1, context.TargetKeywordStart);
    }

    [Fact]
    public void 空白輸入不建議()
    {
        Assert.False(SqlCompletionPolicy.Participates(
            SqlCompletionContextAnalyzer.Analyze(string.Empty),
            triggerAfterCharacters: 1));
    }

    /// <summary>
    /// 正在打的是一個數值常值時不開清單。
    /// </summary>
    /// <remarks>
    /// T-SQL 的一般識別字不能以數字開頭，所以清單裡沒有一項會是對的。位置分析
    /// 在這裡也幫不上忙——運算子之後一律是 <c>Any</c>，於是整個目錄進場，
    /// 模糊比對把 <c>10</c> 對到 <c>LOG10</c>，而使用者順手按下 Enter 就把數字
    /// 換成了一個函式名稱。<c>1.</c> 的點號不當成限定字是同一條理由。
    /// </remarks>
    [Theory]
    [InlineData("UPDATE #Loan SET Fine = Fine - 1")]
    [InlineData("UPDATE #Loan SET Fine = Fine - 10")]
    [InlineData("SELECT TOP 1")]
    [InlineData("SELECT * FROM dbo.Loan WHERE ReaderId = 12")]

    // 小數點與十六進位一樣拆得出以數字開頭的詞元。
    [InlineData("SELECT 1.5")]
    [InlineData("SELECT 0x1F")]
    public void 數值常值不建議(string textBeforeCaret)
    {
        Assert.Equal(SqlCompletionSlot.Inert, SqlCompletionContextAnalyzer.Analyze(textBeforeCaret).Slot);
    }

    /// <summary>數字只在詞元開頭才算數值常值。</summary>
    /// <remarks>
    /// <c>Cat_BookCopy2</c> 這種名字很常見，而暫存資料表的 <c>#</c> 也在詞元開頭。
    /// 把整個詞元含不含數字當成判準的話，收掉的是使用者真的要補的名稱。
    /// </remarks>
    [Theory]
    [InlineData("SELECT * FROM dbo.Cat_BookCopy2", "Cat_BookCopy2")]
    [InlineData("SELECT * FROM #Loan2", "#Loan2")]
    public void 數字不在開頭時照常建議(string textBeforeCaret, string prefix)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.Equal(SqlCompletionSlot.Grammar, context.Slot);
        Assert.Equal(prefix, context.Prefix);
    }

    /// <summary>
    /// 使用者正在取名字的位置不開清單。
    /// </summary>
    /// <remarks>
    /// 清單裡沒有一項會是對的，而彈出來的唯一效果是使用者順手按下 Enter，
    /// 剛打的 <c>a</c> 被換成 <c>ALTER PROCEDURE</c>——要按復原才救得回來。
    /// </remarks>
    [Theory]
    [InlineData("SELECT * FROM (SELECT 1 AS a) AS a")]
    [InlineData("SELECT * FROM dbo.PUBLISHER AS c")]
    [InlineData("SELECT c.PUBL_CODE AS co")]
    [InlineData("DECLARE @pub")]
    [InlineData("CREATE PROCEDURE dbo.usp")]
    [InlineData("CREATE NONCLUSTERED INDEX IX")]
    [InlineData("WITH Recent AS (SELECT 1 AS a), CTE")]
    [InlineData("SELECT PublCode INTO #Pub")]
    public void 取名字的位置不建議(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.Equal(SqlCompletionSlot.Name, context.Slot);
        Assert.False(SqlCompletionPolicy.Participates(context, triggerAfterCharacters: 1));
    }

    /// <summary>
    /// 沒有 AS 的別名那一格照常有清單，但不預先選中。
    /// </summary>
    /// <remarks>
    /// 打到一半的 <c>b</c> 可能是別名，也可能是 <c>BETWEEN</c>、<c>BY</c> 的開頭。
    /// 軟選時 Enter 照常換行、別名留在原處，要補關鍵字的人按 Tab。
    /// </remarks>
    [Theory]
    [InlineData(";WITH CTE_TEST AS (SELECT 1 AS a)\r\nSELECT * FROM CTE_TEST a")]
    [InlineData("SELECT * FROM CTE_TEST AS a INNER JOIN dbo.Cat_BookCopy b")]
    [InlineData("SELECT c.PUBL_CODE co")]
    [InlineData("SELECT * FROM (SELECT 1 AS a) a")]
    [InlineData("SELECT * FROM t JOIN (SELECT 1 AS a) x")]
    [InlineData(";WITH CTE")]
    public void 可能是別名的位置軟選(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.Equal(SqlCompletionSlot.MaybeName, context.Slot);
        Assert.True(SqlCompletionPolicy.Participates(context, triggerAfterCharacters: 1));
        Assert.True(SqlCompletionPolicy.UsesSoftSelection(context));
    }

    /// <summary>
    /// 文法強制別名的括號之後列得出 <c>AS</c>，而且軟選。
    /// </summary>
    /// <remarks>
    /// 判成一定是名字時清單整個不開，寫 <c>AS v(a)</c> 的人打不出 AS；
    /// 軟選讓直接寫別名的人按 Enter 照常換行。
    /// </remarks>
    [Theory]
    [InlineData("SELECT * FROM (VALUES (1)) A")]
    [InlineData("SELECT * FROM (SELECT 1 AS a) A")]
    [InlineData("SELECT * FROM t CROSS APPLY (SELECT 1 AS a) A")]
    [InlineData("MERGE Loan USING (SELECT * FROM Copy) A")]
    [InlineData("SELECT * FROM t PIVOT (SUM(x) FOR y IN ([a])) A")]
    public void 必填別名的括號之後列得出AS(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);
        var suggestions = BuiltInSuggestionCatalog.Create(SqlSnippetLibrary.Empty);

        Assert.True(SqlCompletionPolicy.Participates(context, triggerAfterCharacters: 1));
        Assert.True(SqlCompletionPolicy.UsesSoftSelection(context));
        Assert.Contains(
            SuggestionContextFilter.Filter(suggestions, context),
            suggestion => suggestion.Kind == SuggestionKind.Keyword &&
                suggestion.DisplayText == "AS");
    }

    /// <summary>
    /// 換行之後恢復建議，別名寫完之後也是。
    /// </summary>
    /// <remarks>
    /// 這兩個位置分別要接得了下一個子句與下一個敘述。抑制別名清單不能把它們
    /// 一起收掉——那是把一個問題換成另一個問題。
    /// </remarks>
    [Theory]
    [InlineData("SELECT * FROM dbo.PUBLISHER\r\nWHE", "WHERE")]
    [InlineData("SELECT * FROM dbo.PUBLISHER\r\nSEL", "SELECT")]
    [InlineData("SELECT * FROM dbo.PUBLISHER a INN", "INNER")]
    [InlineData("SELECT PublCode FR", "FROM")]
    public void 別名位置之外照常建議關鍵字(string textBeforeCaret, string keyword)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);
        var suggestions = BuiltInSuggestionCatalog.Create(SqlSnippetLibrary.Empty);

        Assert.True(SqlCompletionPolicy.Participates(context, triggerAfterCharacters: 1));
        Assert.Contains(
            SuggestionContextFilter.Filter(suggestions, context),
            suggestion => suggestion.Kind == SuggestionKind.Keyword &&
                suggestion.DisplayText == keyword);
    }

    /// <summary>
    /// <c>AS</c> 後面不是名字的時候，清單照常。
    /// </summary>
    /// <remarks>
    /// 預存程序與檢視的主體開頭就在 <c>AS</c> 之後，那裡少了 <c>BEGIN</c>、
    /// <c>SELECT</c> 的話，這個修正就從一個問題換成另一個問題。主體是一句的開頭。
    /// </remarks>
    [Theory]
    [InlineData("CREATE PROCEDURE dbo.p AS BEG", "BEGIN")]
    [InlineData("CREATE VIEW v AS SEL", "SELECT")]
    public void AS之後是主體時照常建議(string textBeforeCaret, string keyword)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);
        var suggestions = BuiltInSuggestionCatalog.Create(SqlSnippetLibrary.Empty);

        Assert.Equal(SqlCompletionSlot.Grammar, context.Slot);
        Assert.Equal(SqlKeywordPosition.StatementStart, context.KeywordPosition);
        Assert.Contains(
            SuggestionContextFilter.Filter(suggestions, context),
            suggestion => suggestion.Kind == SuggestionKind.Keyword &&
                suggestion.DisplayText == keyword);
    }

    /// <summary>別名寫完之後就恢復正常，那裡要的是 WHERE、JOIN 這些子句關鍵字。</summary>
    /// <remarks>
    /// 換行之後多出來的 <c>StatementStart</c> 是另一條規則，見
    /// <c>SqlKeywordPositionAnalyzer.AddStatementStartOnNewLine</c>。
    /// </remarks>
    [Fact]
    public void 別名寫完之後恢復建議()
    {
        var context = SqlCompletionContextAnalyzer.Analyze("SELECT * FROM (SELECT 1 AS a) d\r\nWHE");

        Assert.Equal(SqlCompletionSlot.Grammar, context.Slot);
        Assert.Equal(
            SqlKeywordPosition.TableSourceTail | SqlKeywordPosition.StatementStart,
            context.KeywordPosition);
    }

    /// <summary>
    /// FETCH、RESTORE、REVOKE、BULK INSERT、CREATE LOGIN 的 FROM 後面不是資料表，
    /// 判準與位置分析、範圍分析同一條。
    /// </summary>
    [Theory]
    [InlineData("FETCH NEXT FROM ")]
    [InlineData("REVOKE SELECT ON dbo.Loan FROM ")]
    [InlineData("BULK INSERT dbo.Loan FROM ")]
    [InlineData("CREATE LOGIN Lib_Reader FROM ")]
    [InlineData("SELECT TRIM('x' FROM ")]
    [InlineData("SELECT TRIM(LEADING '0' FROM ")]
    [InlineData("SELECT {fn EXTRACT(HOUR FROM ")]
    public void 不接資料來源的FROM之後不列資料表(string textBeforeCaret)
    {
        Assert.NotEqual(CompletionTarget.DataSource, SqlCompletionContextAnalyzer.Analyze(textBeforeCaret).Target);
    }

    /// <summary>
    /// FETCH 的 INTO 接的是變數清單：逗號之後與清單寫完之後都不是資料來源清單。
    /// </summary>
    [Theory]
    [InlineData("FETCH c INTO @a, ")]
    [InlineData("FETCH NEXT FROM c INTO @a, ")]
    [InlineData("FETCH NEXT FROM c INTO @a ")]
    public void FETCH的INTO清單不是資料來源(string textBeforeCaret)
    {
        var context = SqlCompletionContextAnalyzer.Analyze(textBeforeCaret);

        Assert.NotEqual(CompletionTarget.DataSource, context.Target);
        Assert.Equal(SqlKeywordPosition.Any, context.KeywordPosition);
    }
}
