using System;
using System.Linq;
using SqlAssist.Metadata.Model;
using Xunit;

namespace SqlAssist.Metadata.Tests.Model;

public sealed class SqlObjectLookupTests
{
    [Theory]
    [InlineData("SELECT * FROM dbo.Lib_Reader", "Lib_Reader")]
    [InlineData("SELECT * FROM [dbo].[Lib_Reader]", "Lib_Reader")]
    [InlineData("SELECT * FROM \"dbo\".\"Lib_Reader\"", "Lib_Reader")]
    [InlineData("SELECT r FROM dbo.Lib_Reader r", "r FROM")]
    public void 同一份語法分析在冷啟動與清除後都能重新辨識(string sql, string hover)
    {
        var lookup = Assert.IsType<SqlObjectLookup>(SqlObjectLookup.Create(sql, sql.IndexOf(hover, StringComparison.Ordinal)));
        Assert.Null(lookup.FindCandidate(null));
        Assert.Null(lookup.FindCandidate(SqlDatabaseSnapshot.Empty));

        var before = Table(1, "Library");
        Assert.Same(before, lookup.FindCandidate(Snapshot(before))!.Object);

        // 文字完全不變；清快取及物件重建不能沿用舊 object_id 或負面結果。
        Assert.Null(lookup.FindCandidate(SqlDatabaseSnapshot.Empty));
        var after = Table(2, "Library");
        Assert.Same(after, lookup.FindCandidate(Snapshot(after))!.Object);
    }

    [Fact]
    public void 同名同編號物件切換資料庫後採用新快照()
    {
        const string sql = "SELECT * FROM dbo.Lib_Reader";
        var lookup = SqlObjectLookup.Create(sql, sql.Length - 1)!;
        var before = Table(1, "Library");
        var after = Table(1, "LibArchive");

        Assert.Same(before, lookup.FindCandidate(Snapshot(before))!.Object);
        Assert.Same(after, lookup.FindCandidate(Snapshot(after))!.Object);
    }

    [Fact]
    public void 欄位明細背景載回與刷新不需要變更文字()
    {
        const string sql = "SELECT r.ReaderId FROM dbo.Lib_Reader r";
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("ReaderId", StringComparison.Ordinal))!;
        var table = Table(1, "Library");
        var candidate = lookup.FindCandidate(Snapshot(table))!;
        Assert.True(candidate.NeedsColumn);
        Assert.Null(lookup.Locate(candidate)!.Column);

        var column = new SqlColumnInfo(1, "ReaderId", "int", false);
        Assert.Same(column, lookup.Locate(candidate, new SqlObjectDetail(table, new[] { column }))!.Column);

        var updated = new SqlColumnInfo(1, "ReaderId", "bigint", true);
        Assert.Same(updated, lookup.Locate(candidate, new SqlObjectDetail(table, new[] { updated }))!.Column);
        Assert.Null(lookup.Locate(candidate, new SqlObjectDetail(table)));
    }

    [Fact]
    public void 真正查無物件之後新增也能辨識()
    {
        const string sql = "SELECT * FROM dbo.Lib_Reader";
        var lookup = SqlObjectLookup.Create(sql, sql.Length - 1)!;
        var missing = new SqlDatabaseSnapshot("Library", Array.Empty<SqlObjectInfo>(), new[] { "dbo" },
            Array.Empty<string>(), DateTimeOffset.UtcNow);

        Assert.Null(lookup.FindCandidate(missing));
        Assert.NotNull(lookup.FindCandidate(Snapshot(Table(1, "Library"))));
    }

    [Theory]
    [InlineData("SELECT * FROM LibArchive.other.Lib_Reader")]
    [InlineData("SELECT * FROM LibMirror.LibArchive.other.Lib_Reader")]
    public void 跨庫限定詞不退回其他結構描述的同名物件(string sql)
    {
        var lookup = SqlObjectLookup.Create(sql, sql.Length - 1)!;
        Assert.Null(lookup.FindCandidate(Snapshot(Table(1, "LibArchive"))));
    }

    /// <summary>
    /// 指令碼自己宣告的名稱不必等連線，也不必等快取。
    /// </summary>
    /// <remarks>
    /// 中繼資料對這三種一列都查不到——暫存資料表在 tempdb 裡、資料表變數不是
    /// <c>sys.objects</c> 裡的物件、CTE 只存在於這份指令碼裡。只問快照的症狀是
    /// 滑鼠停上去什麼都沒有，而使用者上一行才剛把它寫出來。
    /// </remarks>
    [Theory]
    [InlineData(
        "CREATE TABLE #TempTest (ID INT, Name NVARCHAR(50)); SELECT * FROM #TempTest",
        "#TempTest",
        SqlObjectKind.TemporaryTable)]
    [InlineData(
        "DECLARE @rows TABLE (ID INT, Name NVARCHAR(50)); SELECT * FROM @rows",
        "@rows",
        SqlObjectKind.TableVariable)]
    [InlineData(
        ";WITH c AS (SELECT ID, Name FROM dbo.Lib_Reader) SELECT * FROM c",
        "c",
        SqlObjectKind.CommonTableExpression)]
    public void 指令碼宣告的資料來源不必等連線就辨識得出來(string sql, string name, SqlObjectKind kind)
    {
        var lookup = SqlObjectLookup.Create(sql, sql.LastIndexOf(name, StringComparison.Ordinal))!;

        // 沒有快照就是「還沒連上、或快取還沒載入」，這一支不受它影響。
        var candidate = lookup.FindCandidate(null)!;

        Assert.False(candidate.NeedsColumn);
        Assert.Equal(kind, candidate.Object.Kind);
        Assert.Equal(name, candidate.Object.Name);
        Assert.Equal(new[] { "ID", "Name" }, candidate.ScriptDetail!.Columns.Select(column => column.Name));

        // 明細跟著位置一起交出去；呼叫端不必回頭問中繼資料，問了也只會白跑一次。
        Assert.Same(candidate.ScriptDetail, lookup.Locate(candidate)!.Detail);
    }

    /// <summary>
    /// 欄位讀不出來、甚至宣告已經不在文字裡的暫存資料表，照樣認得出來。
    /// </summary>
    /// <remarks>建立它的那一段常常執行完就刪掉了，資料表還在查詢視窗的連線上。</remarks>
    [Theory]
    [InlineData("SELECT * INTO #Copy FROM dbo.Loan; SELECT * FROM #Copy", "#Copy")]
    [InlineData("SELECT * FROM #Copy", "#Copy")]
    [InlineData("SELECT * FROM #Copy AS c", "#Copy")]
    [InlineData("SELECT * FROM #Copy AS c", "c")]
    [InlineData("SELECT * FROM ##Copy", "##Copy")]
    public void 讀不出欄位的暫存資料表也辨識得出來(string sql, string name)
    {
        var lookup = SqlObjectLookup.Create(sql, sql.LastIndexOf(name, StringComparison.Ordinal))!;
        var candidate = lookup.FindCandidate(null)!;

        Assert.False(candidate.NeedsColumn);
        Assert.Equal(SqlObjectKind.TemporaryTable, candidate.Object.Kind);
        Assert.EndsWith("#Copy", candidate.Object.Name);
        Assert.Empty(lookup.Locate(candidate)!.Detail!.Columns);
    }

    /// <summary>不知道有哪些欄位，就不能說某個欄位是別張表的；暫存程序也不是資料表。</summary>
    [Theory]
    [InlineData("SELECT * INTO #Copy FROM dbo.Loan; SELECT CopyNo FROM #Copy", "CopyNo")]
    [InlineData("SELECT * INTO #Copy FROM dbo.Loan; SELECT #Copy.CopyNo FROM #Copy", "CopyNo")]
    [InlineData("SELECT * INTO #Copy FROM dbo.Loan; CREATE TABLE #Loan (CopyNo INT); SELECT CopyNo FROM #Loan, #Copy", "CopyNo")]
    [InlineData("EXEC #Copy", "#Copy")]
    public void 讀不出欄位時不亂猜(string sql, string name)
    {
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf(name, sql.LastIndexOf(';') + 1, StringComparison.Ordinal))!;
        var candidate = lookup.FindCandidate(null);

        Assert.Null(candidate is null ? null : lookup.Locate(candidate));
    }

    /// <summary>限定字指向指令碼宣告的資料來源時，游標底下的是它的欄位。</summary>
    [Theory]
    [InlineData("CREATE TABLE #Loan (CopyNo INT); SELECT t.CopyNo FROM #Loan t")]
    [InlineData("CREATE TABLE #Loan (CopyNo INT); SELECT #Loan.CopyNo FROM #Loan")]
    public void 指令碼宣告的資料來源也解析得出欄位(string sql)
    {
        var lookup = SqlObjectLookup.Create(sql, sql.LastIndexOf("CopyNo", StringComparison.Ordinal))!;
        var candidate = lookup.FindCandidate(null)!;

        Assert.True(candidate.NeedsColumn);
        Assert.Equal("CopyNo", lookup.Locate(candidate)!.Column!.Name);
    }

    /// <summary>
    /// 別名優先於同名的宣告，與資料庫物件同一條規則。
    /// </summary>
    /// <remarks>
    /// 少了這一條，指令碼別處剛好有一個叫 <c>c</c> 的 CTE，就會讓
    /// <c>FROM dbo.Lib_Reader c</c> 之後的 <c>c</c> 指到那個 CTE 去。
    /// </remarks>
    [Fact]
    public void 別名指向資料庫物件時不被同名的CTE搶走()
    {
        const string sql = ";WITH c AS (SELECT ID FROM dbo.Other) SELECT * FROM dbo.Lib_Reader c";
        var lookup = SqlObjectLookup.Create(sql, sql.Length - 1)!;

        var table = Table(1, "Library");

        Assert.Null(lookup.FindCandidate(null));
        Assert.Same(table, lookup.FindCandidate(Snapshot(table))!.Object);
    }

    /// <summary>
    /// 沒有限定字的欄位也要認得出來。
    /// </summary>
    /// <remarks>
    /// 少了這一條，<c>SELECT ReaderId FROM dbo.Lib_Reader</c> 停在 <c>ReaderId</c> 上
    /// 什麼都沒有，多打一個別名寫成 <c>r.ReaderId</c> 卻答得出來。
    /// </remarks>
    [Theory]
    [InlineData("SELECT ReaderId FROM dbo.Lib_Reader")]
    [InlineData("SELECT * FROM dbo.Lib_Reader WHERE ReaderId = 1")]
    [InlineData("UPDATE dbo.Lib_Reader SET ReaderId = 1")]
    public void 未限定的欄位也解析得出所屬資料表(string sql)
    {
        var table = Table(1, "Library");
        var column = new SqlColumnInfo(1, "ReaderId", "int", false);
        var detail = new SqlObjectDetail(table, new[] { column });
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("ReaderId", StringComparison.Ordinal))!;

        var candidate = lookup.FindCandidate(Snapshot(table), _ => detail)!;

        Assert.True(candidate.NeedsColumn);
        Assert.Same(table, candidate.Object);
        Assert.Same(column, lookup.Locate(candidate, detail)!.Column);

        // 明細還沒進快取時不亂猜；呼叫端預載之後同一份語法分析要能重新回答。
        Assert.Null(lookup.FindCandidate(Snapshot(table)));
    }

    /// <summary>指令碼自己宣告的來源不必等連線，未限定的欄位也一樣。</summary>
    [Theory]
    [InlineData("CREATE TABLE #Loan (CopyNo INT); SELECT CopyNo FROM #Loan", "#Loan")]
    [InlineData("DECLARE @rows TABLE (CopyNo INT); SELECT CopyNo FROM @rows", "@rows")]
    [InlineData(";WITH c AS (SELECT CopyNo FROM dbo.Loan) SELECT CopyNo FROM c", "c")]
    public void 未限定的欄位在指令碼宣告的來源上不必等連線(string sql, string name)
    {
        var lookup = SqlObjectLookup.Create(sql, sql.LastIndexOf("CopyNo", StringComparison.Ordinal))!;

        var candidate = lookup.FindCandidate(null)!;

        Assert.True(candidate.NeedsColumn);
        Assert.Equal(name, candidate.Object.Name);
        Assert.Equal("CopyNo", lookup.Locate(candidate)!.Column!.Name);
    }

    /// <summary>
    /// 停在資料來源那一段名稱上時它是物件，不是同名的欄位。
    /// </summary>
    /// <remarks>
    /// 少了這一道，<c>FROM Lib_Reader</c> 的那個名稱會被自己的同名欄位搶走，
    /// 提示畫的是一個欄位，而使用者指的是整張表。
    /// </remarks>
    [Theory]
    [InlineData("SELECT * FROM Lib_Reader")]
    [InlineData("SELECT * FROM Lib_Reader AS Lib_Reader")]
    public void 停在資料來源本身時仍然解析成物件(string sql)
    {
        var table = Table(1, "Library");
        var detail = new SqlObjectDetail(table, new[] { new SqlColumnInfo(1, "Lib_Reader", "int", false) });
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("Lib_Reader", StringComparison.Ordinal))!;

        var candidate = lookup.FindCandidate(Snapshot(table), _ => detail)!;

        Assert.False(candidate.NeedsColumn);
        Assert.Same(table, candidate.Object);
    }

    /// <summary>兩個來源都有這個欄位時 T-SQL 自己也判不出來，挑一個等於猜。</summary>
    [Fact]
    public void 兩個來源都有同名欄位時不猜()
    {
        const string sql = "SELECT CopyNo FROM dbo.Lib_Reader r JOIN dbo.Loan l ON r.ReaderId = l.ReaderId";
        var reader = Table(1, "Library");
        var loan = new SqlObjectInfo(2, "dbo", "Loan", SqlObjectKind.Table, "Library");
        var snapshot = new SqlDatabaseSnapshot(
            "Library",
            new[] { reader, loan },
            new[] { "dbo" },
            Array.Empty<string>(),
            DateTimeOffset.UtcNow);
        var column = new SqlColumnInfo(1, "CopyNo", "int", false);
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("CopyNo", StringComparison.Ordinal))!;

        Assert.Null(lookup.FindCandidate(snapshot, owner => new SqlObjectDetail(owner, new[] { column })));
    }

    /// <summary>
    /// 保留字裸寫一定不是欄位參考，別為它把來源明細掃過一輪。
    /// </summary>
    /// <remarks>
    /// 滑鼠停在 <c>SELECT</c>、<c>FROM</c> 上的次數遠多於停在欄位上，而那條路徑
    /// 在滑鼠移動的軌跡上。加了方括號就是識別字，那時照樣要回答。
    /// </remarks>
    [Fact]
    public void 保留字不會去問來源明細()
    {
        var table = Table(1, "Library");
        var detail = new SqlObjectDetail(table, new[] { new SqlColumnInfo(1, "Key", "int", false) });

        const string bare = "SELECT Key FROM dbo.Lib_Reader";
        var asked = 0;
        var lookup = SqlObjectLookup.Create(bare, bare.IndexOf("Key", StringComparison.Ordinal))!;

        Assert.Null(lookup.FindCandidate(Snapshot(table), _ => { asked++; return detail; }));
        Assert.Equal(0, asked);

        const string quoted = "SELECT [Key] FROM dbo.Lib_Reader";
        var quotedLookup = SqlObjectLookup.Create(quoted, quoted.IndexOf("Key", StringComparison.Ordinal))!;

        Assert.True(quotedLookup.FindCandidate(Snapshot(table), _ => detail)!.NeedsColumn);
    }

    /// <summary>等得起查詢的呼叫端靠這一份決定要把哪幾份明細載齊。</summary>
    [Fact]
    public void 未限定的欄位交得出要載明細的來源()
    {
        const string sql = "SELECT ReaderId FROM dbo.Lib_Reader";
        var table = Table(1, "Library");
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("ReaderId", StringComparison.Ordinal))!;

        Assert.Same(table, Assert.Single(lookup.FindColumnSources(Snapshot(table))));

        // 停在資料來源自己身上時沒有欄位要解析，也就沒有明細要載。
        var onSource = SqlObjectLookup.Create(sql, sql.IndexOf("Lib_Reader", StringComparison.Ordinal))!;
        Assert.Empty(onSource.FindColumnSources(Snapshot(table)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 欄位來源不完整或有歧義時不退回同名物件(bool complete)
    {
        const string sql = "SELECT Branch FROM dbo.Lib_Reader r JOIN dbo.Loan l ON r.ReaderId = l.ReaderId";
        var reader = Table(1, "Library");
        var loan = new SqlObjectInfo(2, "dbo", "Loan", SqlObjectKind.Table, "Library");
        var branch = new SqlObjectInfo(3, "dbo", "Branch", SqlObjectKind.Table, "Library");
        var snapshot = Snapshot(reader, loan, branch);
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("Branch", StringComparison.Ordinal))!;
        var column = new SqlColumnInfo(1, "Branch", "int", false);

        Assert.Null(lookup.FindCandidate(snapshot));
        Assert.Null(lookup.FindCandidate(snapshot, owner => owner == reader || complete
            ? new SqlObjectDetail(owner, new[] { column }) : null));

        // 同一份語法在明細齊全且只有一個來源符合時才能回答。
        var candidate = lookup.FindCandidate(snapshot, owner => new SqlObjectDetail(owner,
            owner == reader ? new[] { column } : Array.Empty<SqlColumnInfo>()));
        Assert.Same(reader, candidate!.Object);
        Assert.True(candidate.NeedsColumn);
    }

    [Theory]
    [InlineData("LibArchive.dbo.Loan l")]
    [InlineData("LibMirror.LibArchive.dbo.Loan l")]
    [InlineData("(SELECT Branch FROM dbo.Loan) l")]
    public void 不可解析的來源不能被忽略而讓另一來源勝出(string source)
    {
        var sql = "SELECT Branch FROM dbo.Lib_Reader r JOIN " + source + " ON 1 = 1";
        var reader = Table(1, "Library");
        var column = new SqlColumnInfo(1, "Branch", "int", false);
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("Branch", StringComparison.Ordinal))!;
        Assert.Null(lookup.FindCandidate(Snapshot(reader), owner => new SqlObjectDetail(owner, new[] { column })));
    }

    [Theory]
    [InlineData("LibArchive.dbo.Lib_Reader r")]
    [InlineData("LibMirror.LibArchive.dbo.Lib_Reader r")]
    [InlineData("(SELECT ReaderId FROM dbo.Lib_Reader) r")]
    public void 限定欄位的來源不可解析時不借用本機同名物件(string source)
    {
        var sql = "SELECT r.ReaderId FROM " + source;
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("ReaderId", StringComparison.Ordinal))!;
        var namedLikeColumn = new SqlObjectInfo(2, "dbo", "ReaderId", SqlObjectKind.Table, "Library");
        Assert.Null(lookup.FindCandidate(Snapshot(Table(1, "Library"), namedLikeColumn)));
    }

    [Fact]
    public void 自我連接明細只載一次但欄位仍有歧義()
    {
        const string sql = "SELECT ReaderId FROM dbo.Lib_Reader r JOIN dbo.Lib_Reader other ON 1 = 1";
        var table = Table(1, "Library");
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("ReaderId", StringComparison.Ordinal))!;
        Assert.Single(lookup.FindColumnSources(Snapshot(table)));
        Assert.Null(lookup.FindCandidate(Snapshot(table), owner => new SqlObjectDetail(owner,
            new[] { new SqlColumnInfo(1, "ReaderId", "int", false) })));
    }

    [Fact]
    public void 指令碼來源不載入同名的資料庫物件()
    {
        const string sql = ";WITH Lib_Reader AS (SELECT ReaderId FROM dbo.Loan) SELECT ReaderId FROM Lib_Reader";
        var lookup = SqlObjectLookup.Create(sql, sql.LastIndexOf("ReaderId", StringComparison.Ordinal))!;
        Assert.Empty(lookup.FindColumnSources(Snapshot(Table(1, "Library"))));
    }

    [Theory]
    [InlineData("ReaderId")]
    [InlineData("r.ReaderId")]
    [InlineData("r")]
    public void 跨庫省略結構描述也不能借用同名CTE(string target)
    {
        var sql = ";WITH Lib_Reader AS (SELECT ReaderId FROM dbo.Loan) SELECT " + target +
            " FROM LibArchive..Lib_Reader r";
        var position = sql.IndexOf("SELECT " + target + " FROM LibArchive", StringComparison.Ordinal) + 7;
        if (target.Contains('.'))
        {
            position += 2;
        }

        var lookup = SqlObjectLookup.Create(sql, position)!;
        Assert.Null(lookup.FindCandidate(Snapshot(Table(1, "Library"))));
    }

    [Fact]
    public void 明細不完整仍會詢問其餘來源供背景預載()
    {
        const string sql = "SELECT ReaderId FROM dbo.Lib_Reader r JOIN dbo.Loan l ON 1 = 1";
        var table = Table(1, "Library");
        var loan = new SqlObjectInfo(2, "dbo", "Loan", SqlObjectKind.Table, "Library");
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("ReaderId", StringComparison.Ordinal))!;
        var asked = new System.Collections.Generic.List<SqlObjectInfo>();
        Assert.Null(lookup.FindCandidate(Snapshot(table, loan), owner => { asked.Add(owner); return null; }));
        Assert.Equal(new[] { table, loan }, asked);
    }

    [Theory]
    [InlineData("SELECT Lib_Reader FROM dbo.Lib_Reader", "Lib_Reader")]
    [InlineData("SELECT r FROM dbo.Lib_Reader r", "r")]
    public void 欄位與來源名稱或別名相同時仍優先採用欄位(string sql, string name)
    {
        var table = Table(1, "Library");
        var detail = new SqlObjectDetail(table, new[] { new SqlColumnInfo(1, name, "int", false) });
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf(name, StringComparison.Ordinal))!;
        var candidate = lookup.FindCandidate(Snapshot(table), _ => detail);
        Assert.True(candidate!.NeedsColumn);
        Assert.Equal(name, lookup.Locate(candidate, detail)!.Column!.Name);
    }

    /// <summary>
    /// 跨資料庫的來源換得到自己那個目錄的快照時，欄位就要答得出來。
    /// </summary>
    /// <remarks>
    /// 從前這一支只認得目前這條連線的快照，跨庫來源一律解析不出來——症狀是
    /// <c>FROM LibArchive.dbo.Lib_Reader r</c> 之後 <c>r.ReaderId</c> 停上去什麼
    /// 都沒有，而同一份欄位在建議清單裡列得出來（那一邊早就逐來源換目錄了）。
    /// 未限定的欄位更慘：只要敘述裡有一個跨庫來源，整段判斷就跟著放棄。
    /// </remarks>
    [Theory]
    [InlineData("SELECT r.ReaderId FROM LibArchive.dbo.Lib_Reader r", "ReaderId")]
    [InlineData("SELECT ReaderId FROM LibArchive.dbo.Lib_Reader r", "ReaderId")]
    public void 跨庫來源換得到目錄時欄位解析得出來(string sql, string hover)
    {
        var remote = Table(7, "LibArchive");
        var detail = new SqlObjectDetail(remote, new[] { new SqlColumnInfo(1, "ReaderId", "int", false) });
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf(hover, StringComparison.Ordinal))!;

        var candidate = lookup.FindCandidate(
            snapshot: null,
            peekDetail: owner => ReferenceEquals(owner, remote) ? detail : null,
            peekSnapshot: path => string.Equals(path.DatabaseName, "LibArchive", StringComparison.OrdinalIgnoreCase)
                ? Snapshot(remote)
                : null)!;

        Assert.True(candidate.NeedsColumn);
        Assert.Same(remote, candidate.Object);
        Assert.Equal("ReaderId", lookup.Locate(candidate, detail)!.Column!.Name);
    }

    /// <summary>換不到那個目錄時仍然不拿本機同名的表頂替。</summary>
    [Theory]
    [InlineData("SELECT r.ReaderId FROM LibArchive.dbo.Lib_Reader r", "ReaderId")]
    [InlineData("SELECT ReaderId FROM LibArchive.dbo.Lib_Reader r", "ReaderId")]
    public void 換不到跨庫目錄時不借用本機同名物件(string sql, string hover)
    {
        var local = Table(1, "Library");
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf(hover, StringComparison.Ordinal))!;

        Assert.Null(lookup.FindCandidate(
            Snapshot(local),
            peekDetail: _ => new SqlObjectDetail(local, new[] { new SqlColumnInfo(1, "ReaderId", "int", false) })));
    }

    /// <summary>要先載哪幾個目錄，只問一次：同一個資料庫的兩張表不排兩輪。</summary>
    [Fact]
    public void 跨庫來源依目錄去重()
    {
        const string sql =
            "SELECT | FROM LibArchive.dbo.Loan l JOIN LibArchive.dbo.Copy c ON l.CopyNo = c.CopyNo JOIN dbo.Branch b ON 1 = 1";
        var lookup = SqlObjectLookup.Create(sql.Replace("|", "x"), sql.IndexOf('|'))!;

        var external = lookup.FindExternalSources();

        Assert.Equal("LibArchive", Assert.Single(external).DatabaseName);
    }

    /// <summary>
    /// 系統結構描述的限定字才退回系統物件；使用者自己的結構描述不套用這一條。
    /// </summary>
    [Theory]
    [InlineData("SELECT * FROM sys.sp_helpindex", "sp_helpindex", true)]
    [InlineData("SELECT * FROM INFORMATION_SCHEMA.TABLES", "TABLES", true)]
    [InlineData("SELECT * FROM dbo.Lib_Reader", "Lib_Reader", false)]
    public void 限定字辨識系統結構描述的退路(string sql, string hover, bool expected)
    {
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf(hover, StringComparison.Ordinal))!;
        Assert.Equal(expected, lookup.TryGetSystemFallbackSchema(out _));
    }

    /// <summary>未限定的 sp_／xp_ 名稱在使用者物件裡找不到時才問這一支。</summary>
    [Theory]
    [InlineData("EXEC sp_help 'dbo.Lib_Reader'", "sp_help")]
    [InlineData("EXEC xp_cmdshell 'dir'", "xp_cmdshell")]
    public void 未限定的系統程序名稱退回sys結構描述(string sql, string hover)
    {
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf(hover, StringComparison.Ordinal))!;
        Assert.True(lookup.TryGetSystemFallbackSchema(out var schema));
        Assert.Equal("sys", schema);
    }

    /// <summary>
    /// 使用者自己的同名物件仍優先：<see cref="SqlObjectLookup.FindCandidate"/> 已經找到
    /// 使用者物件時，呼叫端不會再問 <see cref="SqlObjectLookup.TryGetSystemFallbackSchema"/>
    /// ——這裡驗證的是 <c>ToCandidate</c> 本身對查詢結果的包裝，退路要不要問由呼叫端的
    /// 判斷順序負責（<c>SqlObjectLocator</c> 只在 <c>FindCandidate</c> 落空後才呼叫）。
    /// </summary>
    [Fact]
    public void 系統物件查詢結果包成候選人()
    {
        const string sql = "EXEC sp_help 'dbo.Lib_Reader'";
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("sp_help", StringComparison.Ordinal))!;
        var systemProcedure = new SqlObjectInfo(11, "sys", "sp_help", SqlObjectKind.Procedure, "Library");

        Assert.Null(lookup.ToCandidate(Array.Empty<SqlObjectInfo>()));

        var candidate = lookup.ToCandidate(new[] { systemProcedure });
        Assert.Same(systemProcedure, candidate!.Object);
        Assert.False(candidate.NeedsColumn);
        Assert.Null(candidate.ScriptDetail);
    }

    /// <summary>
    /// 結構描述與表名大小寫不分地相同時，停在哪一段都是那張表。
    /// </summary>
    /// <remarks>
    /// 以前 <c>loan.</c> 被當成那張表自己的公開名稱，停在 <c>Loan</c> 上就變成「那張表的
    /// Loan 欄位」，而那張表沒有這個欄位——Ctrl+F12 回報不是可辨識的資料庫物件；停在
    /// 結構描述上則是剛好被同一個誤認救回來。
    /// </remarks>
    [Theory]
    [InlineData("SELECT * FROM loan.Loan", "Loan")]
    [InlineData("SELECT * FROM loan.Loan", "loan.")]
    [InlineData("SELECT * FROM [loan].[Loan] WHERE 1 = 1", "[loan]")]
    public void 與表名同名的結構描述停在哪一段都是那張表(string sql, string hover)
    {
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf(hover, StringComparison.Ordinal) + 1)!;
        var table = new SqlObjectInfo(1, "loan", "Loan", SqlObjectKind.Table, "Library");
        var snapshot = new SqlDatabaseSnapshot("Library", new[] { table }, new[] { "dbo", "loan" },
            Array.Empty<string>(), DateTimeOffset.UtcNow);

        var candidate = lookup.FindCandidate(snapshot, _ => new SqlObjectDetail(table))!;

        Assert.Same(table, candidate.Object);
        Assert.False(candidate.NeedsColumn);
        Assert.Equal(sql.IndexOf("FROM", StringComparison.Ordinal) + 5, lookup.Reference.Start);
        Assert.Equal("Loan", lookup.Reference.Name);
    }

    /// <summary>別名那一段仍是別名：停在 <c>l</c> 上問的是那張表，不是整串 <c>l.CopyNo</c>。</summary>
    [Fact]
    public void 別名那一段不併進欄位()
    {
        const string sql = "SELECT l.CopyNo FROM dbo.Lib_Reader l";
        var lookup = SqlObjectLookup.Create(sql, sql.IndexOf("l.", StringComparison.Ordinal))!;
        var table = Table(1, "Library");

        Assert.Equal("l", lookup.Reference.Name);
        Assert.Same(table, lookup.FindCandidate(Snapshot(table))!.Object);
    }

    private static SqlObjectInfo Table(int id, string database) =>
        new(id, "dbo", "Lib_Reader", SqlObjectKind.Table, database);

    private static SqlDatabaseSnapshot Snapshot(params SqlObjectInfo[] tables) =>
        new(tables[0].DatabaseName!, tables, new[] { "dbo" }, Array.Empty<string>(), DateTimeOffset.UtcNow);
}
