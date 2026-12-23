using System;
using SqlAssist.Core.Scripting;
using SqlAssist.Metadata.Formatting;
using SqlAssist.Metadata.Model;
using Xunit;

namespace SqlAssist.Metadata.Tests.Formatting;

/// <summary>
/// 少寫了照樣執行得過、建出來卻是另一種資料表的那些特性。
/// </summary>
/// <remarks>
/// 每一種都在 LocalDB 上往返過（建立、產生指令碼、卸除、照指令碼重建、比對目錄檢視），
/// 這裡守的是當時確認過的寫法。
/// </remarks>
public sealed class TSqlTableTraitsTests
{
    [Fact]
    public void 使用者定義型別帶結構描述而且不寫定序()
    {
        var column = Column("Phone", "Phone", new SqlColumnScriptDetail(
            "Phone", 20, 0, 0, collationName: "Chinese_Taiwan_Stroke_CI_AS") { TypeSchemaName = "Lib" });

        Assert.Contains("[Phone] [Lib].[Phone] NULL", Render(SqlScriptOptions.Fidelity, column));
        Assert.Contains("Phone Lib.Phone NULL", Render(SqlScriptOptions.Minimal, column));
    }

    [Theory]
    [InlineData(false, "[Note] [xml] ([dbo].[LoanDoc]) NULL")]
    [InlineData(true, "[Note] [xml] (DOCUMENT [dbo].[LoanDoc]) NULL")]
    public void 具型別的xml寫出結構描述集合(bool document, string expected)
    {
        var column = Column("Note", "xml", new SqlColumnScriptDetail("xml", -1, 0, 0)
        {
            XmlCollectionSchemaName = "dbo",
            XmlCollectionName = "LoanDoc",
            IsXmlDocument = document
        });

        Assert.Contains(expected, Render(SqlScriptOptions.Fidelity, column));
    }

    [Fact]
    public void 資料行集寫出關鍵字()
    {
        var column = Column("Extra", "xml", new SqlColumnScriptDetail("xml", -1, 0, 0) { IsColumnSet = true });

        Assert.Contains("[Extra] [xml] COLUMN_SET FOR ALL_SPARSE_COLUMNS NULL", Render(SqlScriptOptions.Fidelity, column));
    }

    [Fact]
    public void 識別值保留NOT_FOR_REPLICATION()
    {
        var column = new SqlColumnInfo(1, "LoanId", "int", false, isIdentity: true, script: new SqlColumnScriptDetail(
            "int", 4, 10, 0, identitySeed: "1", identityIncrement: "1") { IsIdentityNotForReplication = true });

        Assert.Contains("NOT NULL IDENTITY(1, 1) NOT FOR REPLICATION", Render(SqlScriptOptions.Fidelity, column));
        Assert.Contains("IDENTITY(1,1) NOT FOR REPLICATION NOT NULL", Render(SqlScriptOptions.SsmsNative, column));
    }

    [Fact]
    public void 遮罩不論哪一種風格都寫()
    {
        var protection = new SqlColumnProtection("Mail", "partial(1,\"'\",0)");
        var column = Column("Mail", "nvarchar(50)", new SqlColumnScriptDetail("nvarchar", 100, 0, 0) { IsProtected = true });

        foreach (var options in new[] { SqlScriptOptions.Fidelity, SqlScriptOptions.SsmsNative, SqlScriptOptions.Minimal })
        {
            var script = Render(options, column, protection: protection);

            Assert.Contains("MASKED WITH (FUNCTION = 'partial(1,\"''\",0)') NULL", script);
            Assert.DoesNotContain("-- ", script);
        }
    }

    /// <remarks>加密的字元資料行只收 BIN2 定序，風格說不寫定序時照樣要寫，否則整句執行不了。</remarks>
    [Fact]
    public void 加密的資料行一定寫定序()
    {
        var protection = new SqlColumnProtection(
            "Code", null, "CEK_Lib", "DETERMINISTIC", "AEAD_AES_256_CBC_HMAC_SHA_256");
        var column = Column("Code", "char(10)", new SqlColumnScriptDetail(
            "char", 10, 0, 0, collationName: "Latin1_General_BIN2") { IsProtected = true });

        Assert.Contains(
            "Code char(10) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = CEK_Lib, " +
            "ENCRYPTION_TYPE = DETERMINISTIC, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256') NULL",
            Render(SqlScriptOptions.Minimal, column, protection: protection));
    }

    /// <remarks>連結伺服器上只知道有保護。不寫明的話，那份指令碼看起來與沒有保護的一模一樣。</remarks>
    [Fact]
    public void 讀不到內容的保護寫在資料表前面()
    {
        var column = Column("Mail", "nvarchar(50)", new SqlColumnScriptDetail("nvarchar", 100, 0, 0) { IsProtected = true });

        Assert.StartsWith("-- 資料行 [Mail]", Render(SqlScriptOptions.Fidelity, column));
    }

    [Fact]
    public void 時態資料表寫出期間並在主索引鍵之後開啟版本()
    {
        var storage = new SqlTableStorage
        {
            SystemVersioning = new SqlSystemVersioning("Lib", "LoanHistory", 6, "MONTH")
        };
        var structure = new SqlObjectStructure(
            Detail(Column("LoanId", "int", new SqlColumnScriptDetail("int", 4, 10, 0)),
                Period("ValidFrom", SqlPeriodColumn.RowStart, hidden: true),
                Period("ValidTo", SqlPeriodColumn.RowEnd, hidden: false)),
            indexes: new[]
            {
                new SqlIndexInfo(1, "PK_Loan", new[] { new SqlIndexColumn("LoanId") }, true, true, typeDescription: "CLUSTERED")
            },
            storage: storage);

        var script = Render(structure, SqlScriptOptions.Fidelity);

        Assert.Contains("[ValidFrom] [datetime2] (7) GENERATED ALWAYS AS ROW START HIDDEN NOT NULL,", script);
        Assert.Contains("[ValidTo] [datetime2] (7) GENERATED ALWAYS AS ROW END NOT NULL,", script);
        Assert.Contains("PERIOD FOR SYSTEM_TIME ([ValidFrom], [ValidTo])", script);

        var versioning = script.IndexOf(
            "ALTER TABLE [dbo].[Loan] SET (SYSTEM_VERSIONING = ON (HISTORY_TABLE = [Lib].[LoanHistory], " +
            "HISTORY_RETENTION_PERIOD = 6 MONTH))", StringComparison.Ordinal);
        Assert.True(versioning > script.IndexOf("PRIMARY KEY", StringComparison.Ordinal));
    }

    /// <remarks>目錄檢視上無限期是 -1，寫出來是語法錯誤。</remarks>
    [Fact]
    public void 無限期的保留不寫()
    {
        Assert.Null(new SqlSystemVersioning("dbo", "LoanHistory", -1, "INFINITE").RetentionPeriod);
    }

    [Theory]
    [InlineData("PAGE", ") WITH (DATA_COMPRESSION = PAGE)")]
    [InlineData("NONE", null)]
    public void 堆積的壓縮只在不是預設值時寫(string compression, string? expected)
    {
        var script = Render(new SqlObjectStructure(
            Detail(Column("LoanId", "int", new SqlColumnScriptDetail("int", 4, 10, 0))),
            storage: new SqlTableStorage { HeapCompression = compression }), SqlScriptOptions.Fidelity);

        if (expected is null)
        {
            Assert.DoesNotContain("DATA_COMPRESSION", script);
            return;
        }

        Assert.Contains(expected, script);
    }

    [Fact]
    public void 重建不出來的種類寫在資料表前面()
    {
        var script = Render(new SqlObjectStructure(
            Detail(Column("LoanId", "int", new SqlColumnScriptDetail("int", 4, 10, 0))),
            storage: new SqlTableStorage { SpecialForm = "MEMORY_OPTIMIZED" }), SqlScriptOptions.Fidelity);

        Assert.StartsWith("-- 資料表 [dbo].[Loan] 是 MEMORY_OPTIMIZED", script);
    }

    private static SqlColumnInfo Period(string name, SqlPeriodColumn period, bool hidden) =>
        new(2, name, "datetime2(7)", false, isGeneratedAlways: true,
            script: new SqlColumnScriptDetail("datetime2", 8, 27, 7) { Period = period, IsHidden = hidden });

    private static SqlColumnInfo Column(string name, string dataType, SqlColumnScriptDetail script) =>
        new(1, name, dataType, true, script: script);

    private static SqlObjectDetail Detail(params SqlColumnInfo[] columns) =>
        new(new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table), columns, Array.Empty<SqlParameterInfo>());

    private static string Render(SqlScriptOptions options, SqlColumnInfo column, SqlColumnProtection? protection = null) =>
        Render(
            new SqlObjectStructure(Detail(column))
            {
                ColumnProtections = protection is null ? Array.Empty<SqlColumnProtection>() : new[] { protection }
            },
            options);

    private static string Render(SqlObjectStructure structure, SqlScriptOptions options) =>
        TSqlScriptRenderer.Default.Render(structure, new SqlScriptContext(options));
}
