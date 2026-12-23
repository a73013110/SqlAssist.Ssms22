using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using SqlAssist.Core.Scripting;
using SqlAssist.Metadata.Analysis;
using SqlAssist.Metadata.Formatting;
using SqlAssist.Metadata.Model;
using Xunit;

namespace SqlAssist.Metadata.Tests.Formatting;

/// <summary>
/// 逐項固定每一個選項寫出來的是什麼。
/// </summary>
/// <remarks>
/// 一個選項一條，不靠三組風格的快照涵蓋：快照只說得出「整份變了」，
/// 說不出是哪一個選項變的，而風格是選項的組合，同一個選項在兩組風格底下
/// 可能剛好都是預設值。
/// </remarks>
public sealed class TSqlScriptRendererTests
{
    private static SqlScriptContext Context(SqlScriptOptions options, string? databaseCollation = null) =>
        new(options, databaseCollation, newLine: "\n");

    private static string Render(SqlScriptOptions options, string? databaseCollation = null) =>
        TSqlScriptRenderer.Default.Render(LoanTableFixture.Create(), Context(options, databaseCollation));

    // ── 版面 ──────────────────────────────────────────────────────────

    /// <remarks>
    /// 三組風格括號裡的每一行都縮排；頂格的話資料行會與 <c>CREATE TABLE</c> 齊頭，
    /// 括號裡與括號外看起來同一層。SSMS 那一組用 Tab，其餘用空格。
    /// </remarks>
    [Theory]
    [InlineData(SqlScriptStyle.Fidelity, "    ")]
    [InlineData(SqlScriptStyle.SsmsNative, "\t")]
    [InlineData(SqlScriptStyle.Minimal, "    ")]
    public void 括號裡的資料行依風格縮排(SqlScriptStyle style, string indent)
    {
        var body = Body(Render(SqlScriptOptions.ForStyle(style)));

        Assert.NotEmpty(body);
        Assert.All(body, line => Assert.StartsWith(indent, line, StringComparison.Ordinal));
    }

    /// <remarks>
    /// 內嵌的條件約束與資料行同一層。縮排由各自組字串處自己補的時候，漏掉的那一種
    /// 會單獨頂格——看起來像跑出了括號，而快照只說得出「整份變了」。
    /// </remarks>
    [Fact]
    public void 內嵌的條件約束與資料行同一層()
    {
        var body = Body(Render(SqlScriptOptions.Fidelity with
        {
            PrimaryKeyPlacement = SqlConstraintPlacement.Inline
        }));

        Assert.Contains(body, line => line.StartsWith("    CONSTRAINT [PK_Loan] ", StringComparison.Ordinal));
    }

    /// <remarks>縮排是選項，設成空字串仍要頂格，才有辦法回到舊版的排版。</remarks>
    [Fact]
    public void 縮排設成空字串時資料行頂格()
    {
        var body = Body(Render(SqlScriptOptions.Fidelity with { Indent = string.Empty }));

        Assert.All(body, line => Assert.StartsWith("[", line, StringComparison.Ordinal));
    }

    /// <summary><c>CREATE TABLE</c> 括號裡的那幾行，不含開括號與收括號那一行。</summary>
    /// <remarks>
    /// 認的是「以開括號結尾」而不是「整行只有開括號」：SsmsNative 的開括號接在
    /// 物件名稱後面（<c>BracePlacement.SameLine</c>），只認獨立一行的話那一組會
    /// 取到空清單，而空清單通過任何 <c>Assert.All</c>。
    /// </remarks>
    private static string[] Body(string script) =>
        script.Split('\n')
            .SkipWhile(line => !line.EndsWith("(", StringComparison.Ordinal))
            .Skip(1)
            .TakeWhile(line => !line.StartsWith(")", StringComparison.Ordinal))
            .ToArray();

    // ── 資料行 ────────────────────────────────────────────────────────

    [Fact]
    public void Fidelity風格的資料行把可否為NULL寫在IDENTITY前面()
    {
        Assert.Contains("[LoanId] [int] NOT NULL IDENTITY(1, 1),", Render(SqlScriptOptions.Fidelity));
    }

    [Fact]
    public void SsmsNative風格的資料行把IDENTITY寫在可否為NULL前面()
    {
        Assert.Contains("[LoanId] [int] IDENTITY(1,1) NOT NULL,", Render(SqlScriptOptions.SsmsNative));
    }

    /// <remarks>種子查不到時只寫關鍵字：猜一組 (1, 1) 出來是指令碼在說謊。</remarks>
    [Fact]
    public void 查不到種子時只寫IDENTITY關鍵字()
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Lib_Tag", SqlObjectKind.Table),
                new[] { new SqlColumnInfo(1, "TagId", "int", false, isIdentity: true) }));

        var script = TSqlScriptRenderer.Default.Render(
            structure, Context(SqlScriptOptions.Fidelity));

        Assert.Contains("[TagId] int NOT NULL IDENTITY", script);
        Assert.DoesNotContain("IDENTITY(", script);
    }

    [Fact]
    public void 關掉種子之後只寫IDENTITY關鍵字()
    {
        var script = Render(SqlScriptOptions.Fidelity with { IncludeIdentitySeed = false });

        Assert.Contains("[LoanId] [int] NOT NULL IDENTITY,", script);
    }

    [Theory]
    [InlineData(SqlCollationOutput.Always, true)]
    [InlineData(SqlCollationOutput.Never, false)]
    public void 定序依選項寫出或省略(SqlCollationOutput output, bool expected)
    {
        var script = Render(SqlScriptOptions.Fidelity with { Collation = output });

        Assert.Equal(expected, script.Contains("COLLATE Chinese_Taiwan_Stroke_CI_AS"));
    }

    [Fact]
    public void 與資料庫相同的定序在僅有差異時省略()
    {
        var script = Render(
            SqlScriptOptions.Fidelity with { Collation = SqlCollationOutput.WhenDifferentFromDatabase },
            databaseCollation: "Chinese_Taiwan_Stroke_CI_AS");

        Assert.DoesNotContain("COLLATE", script);
    }

    [Fact]
    public void 與資料庫不同的定序仍然寫出來()
    {
        var script = Render(
            SqlScriptOptions.Fidelity with { Collation = SqlCollationOutput.WhenDifferentFromDatabase },
            databaseCollation: "Latin1_General_CI_AS");

        Assert.Contains("COLLATE Chinese_Taiwan_Stroke_CI_AS", script);
    }

    /// <remarks>
    /// 資料庫定序查不到時一定要寫出來：省略等於讓目的地用自己的資料庫定序，
    /// 而排序、比較與唯一索引的行為會跟著換，畫面上卻看不出差別。
    /// </remarks>
    [Fact]
    public void 查不到資料庫定序時一律寫出資料行定序()
    {
        var script = Render(
            SqlScriptOptions.Fidelity with { Collation = SqlCollationOutput.WhenDifferentFromDatabase },
            databaseCollation: null);

        Assert.Contains("COLLATE Chinese_Taiwan_Stroke_CI_AS", script);
    }

    [Fact]
    public void 預設值條件約束的名稱依選項寫出()
    {
        Assert.Contains(
            "CONSTRAINT [DF_Loan_RenewCount] DEFAULT ((0))",
            Render(SqlScriptOptions.Fidelity));

        Assert.Contains(
            "DEFAULT ((0))",
            Render(SqlScriptOptions.Fidelity with { ConstraintNaming = SqlConstraintNaming.Never }));

        Assert.DoesNotContain(
            "CONSTRAINT [DF_Loan_RenewCount]",
            Render(SqlScriptOptions.Fidelity with { ConstraintNaming = SqlConstraintNaming.Never }));
    }

    /// <remarks>
    /// 系統配的名稱每建一次就換一個，寫進指令碼會讓同一張表在兩個資料庫裡的
    /// 條件約束名稱對不起來。
    /// </remarks>
    [Fact]
    public void 系統配的預設值名稱在僅限使用者命名時省略()
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Lib_Tag", SqlObjectKind.Table),
                new[]
                {
                    new SqlColumnInfo(
                        1, "IsActive", "bit", false, defaultDefinition: "((1))",
                        script: new SqlColumnScriptDetail(
                            "bit", 1, 1, 0,
                            defaultConstraintName: "DF__Lib_Tag__IsAct__2A4B",
                            defaultIsSystemNamed: true))
                }));

        var options = SqlScriptOptions.Fidelity with
        {
            ConstraintNaming = SqlConstraintNaming.OnlyUserNamed
        };

        var script = TSqlScriptRenderer.Default.Render(structure, Context(options));

        Assert.Contains("DEFAULT ((1))", script);
        Assert.DoesNotContain("CONSTRAINT", script);
    }

    [Fact]
    public void 計算資料行寫成AS運算式而不是型別()
    {
        var structure = Computed(persisted: false, nullable: true);

        var script = TSqlScriptRenderer.Default.Render(structure, Context(SqlScriptOptions.Fidelity));

        Assert.Contains("[FullName] AS ([First]+' '+[Last])", script);
        Assert.DoesNotContain("nvarchar", script);
        Assert.DoesNotContain("PERSISTED", script);
    }

    /// <remarks>
    /// 可否為 NULL 只有在 PERSISTED 後面才寫得出來：沒有存下來的計算資料行
    /// 根本不接受那個宣告，硬寫是一段跑不動的指令碼。
    /// </remarks>
    [Fact]
    public void 只有存下來的計算資料行才寫PERSISTED與可否為NULL()
    {
        var script = TSqlScriptRenderer.Default.Render(
            Computed(persisted: true, nullable: false), Context(SqlScriptOptions.Fidelity));

        Assert.Contains("[FullName] AS ([First]+' '+[Last]) PERSISTED NOT NULL", script);
    }

    [Fact]
    public void 稀疏與唯一識別資料行寫在可否為NULL前面()
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Lib_Tag", SqlObjectKind.Table),
                new[]
                {
                    new SqlColumnInfo(
                        1, "RowId", "uniqueidentifier", false,
                        script: new SqlColumnScriptDetail(
                            "uniqueidentifier", 16, 0, 0, isRowGuidCol: true)),
                    new SqlColumnInfo(
                        2, "Note", "nvarchar(50)", true,
                        script: new SqlColumnScriptDetail("nvarchar", 100, 0, 0, isSparse: true))
                }));

        var script = TSqlScriptRenderer.Default.Render(structure, Context(SqlScriptOptions.Fidelity));

        Assert.Contains("[RowId] [uniqueidentifier] ROWGUIDCOL NOT NULL", script);
        Assert.Contains("[Note] [nvarchar] (50) SPARSE NULL", script);
    }

    // ── 型別 ──────────────────────────────────────────────────────────

    [Fact]
    public void 型別的方括號與空格依風格()
    {
        Assert.Contains("[Title] [nvarchar] (200)", Render(SqlScriptOptions.Fidelity));
        Assert.Contains("[Title] [nvarchar](200)", Render(SqlScriptOptions.SsmsNative));
        Assert.Contains("Title nvarchar(200)", Render(SqlScriptOptions.Minimal));
    }

    [Fact]
    public void vector資料行寫出維度與非預設的基底型別()
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Lib_Tag", SqlObjectKind.Table),
                new[]
                {
                    new SqlColumnInfo(
                        1, "Embedding", "vector(3)", true,
                        script: new SqlColumnScriptDetail(
                            "vector", 20, 0, 0, vectorDimensions: 3, vectorBaseType: "float32")),
                    new SqlColumnInfo(
                        2, "Sketch", "vector(5,float16)", true,
                        script: new SqlColumnScriptDetail(
                            "vector", 18, 0, 0, vectorDimensions: 5, vectorBaseType: "float16"))
                }));

        var script = TSqlScriptRenderer.Default.Render(structure, Context(SqlScriptOptions.Fidelity));

        Assert.Contains("[Embedding] [vector] (3) NULL", script);
        Assert.Contains("[Sketch] [vector] (5, float16) NULL", script);
    }

    [Fact]
    public void 最大長度的型別寫成max()
    {
        Assert.Contains("[Remark] [nvarchar] (max)", Render(SqlScriptOptions.Fidelity));
    }

    // ── 條件約束與索引 ────────────────────────────────────────────────

    [Fact]
    public void 主索引鍵依選項內嵌或獨立成敘述()
    {
        var separate = Render(SqlScriptOptions.Fidelity);
        var inline = Render(SqlScriptOptions.SsmsNative);

        Assert.Contains(
            "ALTER TABLE [dbo].[Loan] ADD CONSTRAINT [PK_Loan] PRIMARY KEY CLUSTERED ([LoanId])",
            separate);
        Assert.DoesNotContain("ALTER TABLE [dbo].[Loan] ADD CONSTRAINT [PK_Loan]", inline);
        Assert.Contains("CONSTRAINT [PK_Loan] PRIMARY KEY CLUSTERED ([LoanId] ASC)", inline);
    }

    /// <remarks>主索引鍵不管放哪裡都只能出現一次，兩份的指令碼執行到第二次就失敗。</remarks>
    [Theory]
    [InlineData(SqlScriptStyle.Fidelity)]
    [InlineData(SqlScriptStyle.SsmsNative)]
    [InlineData(SqlScriptStyle.Minimal)]
    public void 主索引鍵只出現一次(SqlScriptStyle style)
    {
        var script = Render(SqlScriptOptions.ForStyle(style));

        Assert.Equal(1, Occurrences(script, "PRIMARY KEY"));
    }

    [Fact]
    public void 遞增的索引鍵資料行依選項省略ASC()
    {
        Assert.Contains(
            "([Status], [LoanTime] DESC) INCLUDE ([IsActive], [DueTime])",
            Render(SqlScriptOptions.Fidelity));

        Assert.Contains(
            "([Status] ASC, [LoanTime] DESC) INCLUDE ([IsActive], [DueTime])",
            Render(SqlScriptOptions.SsmsNative));
    }

    [Fact]
    public void 唯一索引與篩選條件都寫出來()
    {
        var script = Render(SqlScriptOptions.Fidelity);

        Assert.Contains(
            "CREATE UNIQUE NONCLUSTERED INDEX [IX_Loan_2] ON [dbo].[Loan] ([PublicId])",
            script);
        Assert.Contains("WHERE ([IsActive]=(1))", script);
    }

    [Fact]
    public void 關掉索引之後只剩資料表本身()
    {
        var script = Render(SqlScriptOptions.Fidelity with { IncludeIndexes = false });

        Assert.DoesNotContain("CREATE NONCLUSTERED INDEX", script);
        Assert.Contains("CREATE TABLE", script);
    }

    [Fact]
    public void 外來鍵寫成ALTER_TABLE並帶參考動作()
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table),
                new[] { new SqlColumnInfo(1, "CopyId", "int", false) }),
            foreignKeys: new[]
            {
                new SqlForeignKeyInfo(
                    "FK_Loan_Copy",
                    "dbo",
                    "Copy",
                    new[] { new SqlForeignKeyColumn("CopyId", "Id") },
                    deleteAction: "CASCADE")
            });

        var script = TSqlScriptRenderer.Default.Render(structure, Context(SqlScriptOptions.Fidelity));

        Assert.Contains(
            "ALTER TABLE [dbo].[Loan] ADD CONSTRAINT [FK_Loan_Copy] " +
            "FOREIGN KEY ([CopyId]) REFERENCES [dbo].[Copy] ([Id]) ON DELETE CASCADE",
            script);
    }

    [Fact]
    public void 外來鍵依選項加上WITH_NOCHECK()
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table),
                new[] { new SqlColumnInfo(1, "CopyId", "int", false) }),
            foreignKeys: new[]
            {
                new SqlForeignKeyInfo(
                    "FK_Loan_Copy", "dbo", "Copy",
                    new[] { new SqlForeignKeyColumn("CopyId", "Id") })
            });

        var script = TSqlScriptRenderer.Default.Render(
            structure,
            Context(SqlScriptOptions.Fidelity with { ForeignKeysWithNoCheck = true }));

        Assert.Contains("ALTER TABLE [dbo].[Loan] WITH NOCHECK ADD CONSTRAINT [FK_Loan_Copy]", script);
        Assert.DoesNotContain("NOCHECK CONSTRAINT", script);
    }

    /// <remarks>
    /// 與停用的 <c>CHECK</c> 同一條規則：少寫的話重建出來的外來鍵是啟用的，
    /// 開始擋掉來源允許的資料。名稱要留著，停用那一句才指得到同一個條件約束。
    /// </remarks>
    [Theory]
    [InlineData(SqlConstraintNaming.Always)]
    [InlineData(SqlConstraintNaming.OnlyUserNamed)]
    public void 停用的外來鍵以WITH_NOCHECK建立並停回去(SqlConstraintNaming naming)
    {
        var script = RenderForeignKey(
            new SqlForeignKeyInfo(
                "FK__Loan__CopyId__2A4B", "dbo", "Copy",
                new[] { new SqlForeignKeyColumn("CopyId", "Id") },
                deleteAction: "CASCADE", isDisabled: true, isNotForReplication: true, isSystemNamed: true),
            SqlScriptOptions.Fidelity with { ConstraintNaming = naming });

        Assert.Contains(
            "ALTER TABLE [dbo].[Loan] WITH NOCHECK ADD CONSTRAINT [FK__Loan__CopyId__2A4B] " +
            "FOREIGN KEY ([CopyId]) REFERENCES [dbo].[Copy] ([Id]) ON DELETE CASCADE NOT FOR REPLICATION",
            script);
        Assert.Contains("ALTER TABLE [dbo].[Loan] NOCHECK CONSTRAINT [FK__Loan__CopyId__2A4B]", script);
    }

    [Fact]
    public void 系統命名的鍵在僅限使用者命名時省略名稱()
    {
        var options = SqlScriptOptions.Fidelity with { ConstraintNaming = SqlConstraintNaming.OnlyUserNamed };
        var foreignKey = RenderForeignKey(
            new SqlForeignKeyInfo(
                "FK__Loan__CopyId__2A4B", "dbo", "Copy",
                new[] { new SqlForeignKeyColumn("CopyId", "Id") }, isSystemNamed: true),
            options);
        var primaryKey = TSqlScriptRenderer.Default.Render(
            new SqlObjectStructure(
                new SqlObjectDetail(
                    new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table),
                    new[] { new SqlColumnInfo(1, "LoanId", "int", false) }),
                indexes: new[]
                {
                    new SqlIndexInfo(
                        1, "PK__Loan__6E1F6D1A", new[] { new SqlIndexColumn("LoanId") },
                        isPrimaryKey: true, isUnique: true, typeDescription: "CLUSTERED", isSystemNamed: true)
                }),
            Context(options));

        Assert.Contains("ALTER TABLE [dbo].[Loan] ADD FOREIGN KEY ([CopyId])", foreignKey);
        Assert.Contains("ALTER TABLE [dbo].[Loan] ADD PRIMARY KEY CLUSTERED ([LoanId])", primaryKey);
    }

    /// <remarks>資料行存放區在目錄檢視上每一個資料行都標成 INCLUDE、沒有索引鍵；照資料列索引的寫法是語法錯誤。</remarks>
    [Fact]
    public void 資料行存放區索引照自己的語法寫()
    {
        var columns = new[] { new SqlIndexColumn("Days", isIncluded: true), new SqlIndexColumn("LoanId", isIncluded: true) };
        var script = RenderIndexes(
            new SqlIndexInfo(1, "CCI_Loan", columns, typeDescription: "CLUSTERED COLUMNSTORE",
                options: new SqlIndexOptions(dataCompression: "COLUMNSTORE")),
            new SqlIndexInfo(2, "NCCI_Loan", columns, typeDescription: "NONCLUSTERED COLUMNSTORE",
                filterDefinition: "([Days]>(3))", options: new SqlIndexOptions(dataCompression: "COLUMNSTORE_ARCHIVE")));

        Assert.Contains("CREATE CLUSTERED COLUMNSTORE INDEX [CCI_Loan] ON [dbo].[Loan]\n", script);
        Assert.Contains(
            "CREATE NONCLUSTERED COLUMNSTORE INDEX [NCCI_Loan] ON [dbo].[Loan] ([Days], [LoanId]) " +
            "WHERE ([Days]>(3)) WITH (DATA_COMPRESSION = COLUMNSTORE_ARCHIVE)\n",
            script);
    }

    [Theory]
    [InlineData("XML")]
    [InlineData("SPATIAL")]
    [InlineData("NONCLUSTERED HASH")]
    public void 寫不出完整定義的索引種類只留註解(string type)
    {
        var script = RenderIndexes(new SqlIndexInfo(2, "IX_Doc", new[] { new SqlIndexColumn("Days") }, typeDescription: type));

        Assert.DoesNotContain("INDEX [IX_Doc]", script);
        Assert.Contains("-- 未輸出索引 [IX_Doc]：" + type, script);
    }

    private static string RenderIndexes(params SqlIndexInfo[] indexes) =>
        TSqlScriptRenderer.Default.Render(
            new SqlObjectStructure(
                new SqlObjectDetail(
                    new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table),
                    new[] { new SqlColumnInfo(1, "LoanId", "int", false), new SqlColumnInfo(2, "Days", "int", true) }),
                indexes),
            Context(SqlScriptOptions.Fidelity));

    private static string RenderForeignKey(SqlForeignKeyInfo foreignKey, SqlScriptOptions options) =>
        TSqlScriptRenderer.Default.Render(
            new SqlObjectStructure(
                new SqlObjectDetail(
                    new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table),
                    new[] { new SqlColumnInfo(1, "CopyId", "int", false) }),
                foreignKeys: new[] { foreignKey }),
            Context(options));

    // ── 檔頭與健檢註解 ────────────────────────────────────────────────

    [Fact]
    public void 檔頭註解帶出來源與產生時間()
    {
        var context = new SqlScriptContext(
            SqlScriptOptions.Fidelity with { IncludeHeaderComment = true },
            newLine: "\n",
            serverName: "LIB01",
            databaseName: "LibraryDb",
            toolVersion: "SqlAssist 1.2.3",
            generatedAt: new DateTimeOffset(2026, 9, 6, 8, 30, 0, TimeSpan.Zero));

        var script = TSqlScriptRenderer.Default.Render(LoanTableFixture.Create(), context);

        Assert.StartsWith("-- 來源：LIB01.LibraryDb\n", script);
        Assert.Contains("-- 產生時間：2026-09-06 08:30:00Z", script);
        Assert.Contains("-- 工具：SqlAssist 1.2.3", script);
        Assert.Contains("-- 風格：Fidelity", script);
    }

    /// <remarks>
    /// 查不到的欄位整行不寫：一行「來源：（未知）」沒有帶任何資訊。
    /// </remarks>
    [Fact]
    public void 查不到來源時檔頭不留空欄()
    {
        var context = new SqlScriptContext(
            SqlScriptOptions.Fidelity with { IncludeHeaderComment = true },
            newLine: "\n");

        var script = TSqlScriptRenderer.Default.Render(LoanTableFixture.Create(), context);

        Assert.DoesNotContain("-- 來源：", script);
        Assert.DoesNotContain("-- 產生時間：", script);
        Assert.StartsWith("-- 風格：Fidelity", script);
    }

    [Fact]
    public void 關掉檔頭之後第一行就是敘述()
    {
        Assert.StartsWith("CREATE TABLE", Render(SqlScriptOptions.Fidelity));
    }

    [Fact]
    public void 健檢的發現寫成物件前面的註解()
    {
        var script = TSqlScriptRenderer.Default.Render(
            LoanTableFixture.Create(),
            new SqlScriptContext(
                SqlScriptOptions.Fidelity with { IncludeAnalyzerComments = true },
                newLine: "\n",
                analyzer: SqlSchemaAnalyzer.Default));

        Assert.StartsWith("-- [SCHEMA-001][Warning] IX_Loan_3：", script);
        Assert.Contains("-- [SCHEMA-006][Warning] Status：", script);

        // 全是註解的東西後面接一個 GO 沒有意義。
        Assert.DoesNotContain("--\nGO", script);
    }

    /// <remarks>
    /// 跑不跑由分析器決定，寫不寫由選項決定；兩個開關不是重複。
    /// </remarks>
    [Fact]
    public void 沒有分析器或關掉輸出時都不寫健檢註解()
    {
        Assert.DoesNotContain(
            "SCHEMA-",
            TSqlScriptRenderer.Default.Render(
                LoanTableFixture.Create(),
                new SqlScriptContext(
                    SqlScriptOptions.Fidelity with { IncludeAnalyzerComments = true },
                    newLine: "\n")));

        Assert.DoesNotContain(
            "SCHEMA-",
            TSqlScriptRenderer.Default.Render(
                LoanTableFixture.Create(),
                new SqlScriptContext(
                    SqlScriptOptions.Fidelity,
                    newLine: "\n",
                    analyzer: SqlSchemaAnalyzer.Default)));
    }

    // ── 儲存位置 ──────────────────────────────────────────────────────

    [Fact]
    public void 資料表寫出檔案群組與TEXTIMAGE_ON()
    {
        Assert.Contains(") ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]", Render(SqlScriptOptions.Fidelity));
    }

    /// <remarks>
    /// <c>TEXTIMAGE_ON</c> 指的也是一個檔案群組，跟著一起關掉：只留半個儲存位置
    /// 的指令碼，會指名一個在目的地不一定存在的檔案群組。
    /// </remarks>
    [Fact]
    public void 關掉檔案群組之後連TEXTIMAGE_ON都不寫()
    {
        var script = Render(SqlScriptOptions.Fidelity with { IncludeFilegroup = false });

        Assert.DoesNotContain("[PRIMARY]", script);
    }

    [Fact]
    public void 關掉TEXTIMAGE_ON之後只剩檔案群組()
    {
        var script = Render(SqlScriptOptions.Fidelity with { IncludeTextImageOn = false });

        Assert.Contains(") ON [PRIMARY]", script);
        Assert.DoesNotContain("TEXTIMAGE_ON", script);
    }

    /// <remarks>
    /// 沒有 LOB 資料行的資料表在來源上 <c>lob_data_space_id</c> 就是 NULL，
    /// 多寫一個 <c>TEXTIMAGE_ON</c> 出來是憑空多的。
    /// </remarks>
    [Fact]
    public void 沒有LOB資料行時不寫TEXTIMAGE_ON()
    {
        var script = RenderStorage(new SqlTableStorage(new SqlDataSpace("SECONDARY", "FG")));

        Assert.Contains(") ON [SECONDARY]", script);
        Assert.DoesNotContain("TEXTIMAGE_ON", script);
    }

    [Fact]
    public void 索引寫出自己的檔案群組()
    {
        Assert.Contains(
            "CREATE UNIQUE NONCLUSTERED INDEX [IX_Loan_2] ON [dbo].[Loan] ([PublicId]) ON [PRIMARY]",
            Render(SqlScriptOptions.Fidelity));
    }

    [Fact]
    public void 主索引鍵獨立成敘述時也帶檔案群組()
    {
        Assert.Contains(
            "ADD CONSTRAINT [PK_Loan] PRIMARY KEY CLUSTERED ([LoanId]) ON [PRIMARY]",
            Render(SqlScriptOptions.Fidelity));
    }

    /// <remarks>
    /// 分割配置與檔案群組在 sys.data_spaces 裡是同一張表、同一個名稱欄位，
    /// 寫出來的 T-SQL 卻完全不同；當成檔案群組寫會得到一段語法錯誤的指令碼。
    /// </remarks>
    [Fact]
    public void 分割配置寫成配置名稱加分割資料行()
    {
        var script = RenderStorage(
            new SqlTableStorage(new SqlDataSpace("ps_Loan", "PS", "LoanTime")));

        Assert.Contains(") ON [ps_Loan]([LoanTime])", script);
    }

    /// <remarks>
    /// 只寫 <c>ON [ps_Loan]</c> 是語法錯誤，而少一個 ON 子句只是讓它落到預設
    /// 檔案群組——兩者都不對，但後者至少執行得起來。
    /// </remarks>
    [Fact]
    public void 分割配置查不到分割資料行時整段不寫()
    {
        var script = RenderStorage(new SqlTableStorage(new SqlDataSpace("ps_Loan", "PS")));

        Assert.DoesNotContain("ps_Loan", script);
    }

    [Fact]
    public void 關掉分割配置之後不寫那一段()
    {
        var script = RenderStorage(
            new SqlTableStorage(new SqlDataSpace("ps_Loan", "PS", "LoanTime")),
            SqlScriptOptions.Fidelity with { IncludePartitionScheme = false });

        Assert.DoesNotContain("ps_Loan", script);
    }

    /// <remarks>
    /// 一張在 OFF 之下建起來的資料表，用 ON 重建可能直接失敗——而失敗還算好的，
    /// 計算資料行的運算式在兩種設定下算出不同結果才是真的難查。
    /// </remarks>
    [Fact]
    public void SET選項依目錄反推建立當時的值()
    {
        var script = RenderStorage(
            new SqlTableStorage(usesAnsiNulls: false, usesQuotedIdentifier: true),
            SqlScriptOptions.SsmsNative);

        Assert.StartsWith("SET ANSI_NULLS OFF", script);
        Assert.Contains("SET QUOTED_IDENTIFIER ON", script);
    }

    [Fact]
    public void 固定寫ON時不看目錄()
    {
        var script = RenderStorage(
            new SqlTableStorage(usesAnsiNulls: false, usesQuotedIdentifier: false),
            SqlScriptOptions.Fidelity with { SetOptions = SqlSetOptionOutput.AlwaysOn });

        Assert.StartsWith("SET ANSI_NULLS ON", script);
        Assert.Contains("SET QUOTED_IDENTIFIER ON", script);
    }

    // ── 索引選項 ──────────────────────────────────────────────────────

    /// <remarks>
    /// 全是預設值的索引後面掛七、八個 <c>= OFF</c> 沒有一個帶資訊。
    /// </remarks>
    [Fact]
    public void 全是預設值的索引不寫WITH()
    {
        Assert.DoesNotContain("WITH (", Render(SqlScriptOptions.Fidelity));
    }

    [Fact]
    public void 只寫出與預設值不同的索引選項()
    {
        var script = RenderIndexOptions(new SqlIndexOptions(
            fillFactor: 80,
            isPadded: true,
            allowPageLocks: false,
            noRecompute: true,
            dataCompression: "PAGE"));

        Assert.Contains(
            "WITH (PAD_INDEX = ON, FILLFACTOR = 80, STATISTICS_NORECOMPUTE = ON, " +
            "ALLOW_PAGE_LOCKS = OFF, DATA_COMPRESSION = PAGE)",
            script);

        // 這兩個沒有被動過，不該出現。
        Assert.DoesNotContain("ALLOW_ROW_LOCKS", script);
        Assert.DoesNotContain("IGNORE_DUP_KEY", script);
    }

    [Fact]
    public void 沒有壓縮的索引不寫DATA_COMPRESSION()
    {
        Assert.DoesNotContain(
            "DATA_COMPRESSION",
            RenderIndexOptions(new SqlIndexOptions(dataCompression: "NONE")));
    }

    [Fact]
    public void 關掉索引選項之後一個都不寫()
    {
        var script = RenderIndexOptions(
            new SqlIndexOptions(fillFactor: 80),
            SqlScriptOptions.Fidelity with { IncludeNonDefaultIndexOptions = false });

        Assert.DoesNotContain("WITH (", script);
    }

    /// <remarks>
    /// 不停用的話那張表會多出一個來源上不存在的索引——寫入會慢下來，
    /// 而查詢計畫也會跟著改變。
    /// </remarks>
    [Fact]
    public void 停用的索引建完之後再停回去()
    {
        var script = RenderIndexOptions(new SqlIndexOptions(isDisabled: true));

        Assert.Contains("CREATE NONCLUSTERED INDEX [IX_Loan_Status] ON [dbo].[Loan]", script);
        Assert.Contains("ALTER INDEX [IX_Loan_Status] ON [dbo].[Loan] DISABLE", script);

        // 停用不是 WITH 括號裡的選項，寫進去是語法錯誤。
        Assert.DoesNotContain("IS_DISABLED", script);
    }

    /// <remarks>
    /// 主索引鍵與唯一條件約束也停用得了。停用叢集索引之後整張表就讀不到，所以排在所有索引都建完之後；
    /// 風格省略系統配的名稱時也要留著，不然停用指到一個不存在的名字。
    /// </remarks>
    [Theory]
    [InlineData(SqlConstraintPlacement.Inline)]
    [InlineData(SqlConstraintPlacement.SeparateStatement)]
    public void 停用的主索引鍵與唯一條件約束在索引都建完之後停回去(SqlConstraintPlacement placement)
    {
        var disabled = new SqlIndexOptions(isDisabled: true);
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table),
                new[] { new SqlColumnInfo(1, "LoanId", "int", false), new SqlColumnInfo(2, "Status", "tinyint", false) }),
            new[]
            {
                new SqlIndexInfo(1, "PK__Loan__6E1F6D1A", new[] { new SqlIndexColumn("LoanId") },
                    isPrimaryKey: true, isUnique: true, typeDescription: "CLUSTERED", options: disabled, isSystemNamed: true),
                new SqlIndexInfo(2, "UQ__Loan__3BD019AF", new[] { new SqlIndexColumn("Status") },
                    isUnique: true, isUniqueConstraint: true, typeDescription: "NONCLUSTERED", options: disabled, isSystemNamed: true),
                new SqlIndexInfo(3, "IX_Loan_Status", new[] { new SqlIndexColumn("Status") }, typeDescription: "NONCLUSTERED")
            });

        var script = TSqlScriptRenderer.Default.Render(structure, Context(SqlScriptOptions.Fidelity with
        {
            ConstraintNaming = SqlConstraintNaming.OnlyUserNamed,
            PrimaryKeyPlacement = placement,
            UniqueConstraintPlacement = placement
        }));

        Assert.Contains("CONSTRAINT [PK__Loan__6E1F6D1A] PRIMARY KEY", script);
        Assert.Contains("CONSTRAINT [UQ__Loan__3BD019AF] UNIQUE", script);
        var created = script.IndexOf("CREATE NONCLUSTERED INDEX [IX_Loan_Status]", StringComparison.Ordinal);
        var primaryKey = script.IndexOf("ALTER INDEX [PK__Loan__6E1F6D1A] ON [dbo].[Loan] DISABLE", StringComparison.Ordinal);
        Assert.InRange(created, 0, primaryKey);
        Assert.Contains("ALTER INDEX [UQ__Loan__3BD019AF] ON [dbo].[Loan] DISABLE", script);
    }

    // ── CHECK 條件約束 ────────────────────────────────────────────────

    [Fact]
    public void CHECK條件約束寫成ALTER_TABLE()
    {
        Assert.Contains(
            "ALTER TABLE [dbo].[Loan] ADD CONSTRAINT [CK_Loan_RenewCount] CHECK ([RenewCount]>=(0))",
            Render(SqlScriptOptions.Fidelity));
    }

    [Fact]
    public void 關掉CHECK之後一個都不寫()
    {
        Assert.DoesNotContain(
            "CK_Loan_RenewCount",
            Render(SqlScriptOptions.Fidelity with { IncludeCheckConstraints = false }));
    }

    /// <remarks>
    /// 停用狀態非寫不可：省略的話重建出來的資料表會開始擋掉來源允許的資料，
    /// 而那是在資料匯入到一半才發現的那種差異。
    /// </remarks>
    [Fact]
    public void 停用的CHECK以WITH_NOCHECK建立並停回去()
    {
        var script = RenderChecks(
            new SqlCheckConstraint("CK_Loan_Status", "([Status]>(0))", isDisabled: true));

        Assert.Contains(
            "ALTER TABLE [dbo].[Loan] WITH NOCHECK ADD CONSTRAINT [CK_Loan_Status] CHECK ([Status]>(0))",
            script);
        Assert.Contains("ALTER TABLE [dbo].[Loan] NOCHECK CONSTRAINT [CK_Loan_Status]", script);
    }

    [Fact]
    public void 啟用的CHECK不寫多餘的停用敘述()
    {
        Assert.DoesNotContain("NOCHECK", Render(SqlScriptOptions.Fidelity));
    }

    [Fact]
    public void NOT_FOR_REPLICATION寫在CHECK與運算式之間()
    {
        var script = RenderChecks(
            new SqlCheckConstraint("CK_Loan_Status", "([Status]>(0))", isNotForReplication: true));

        Assert.Contains("CHECK NOT FOR REPLICATION ([Status]>(0))", script);
    }

    [Fact]
    public void 系統命名的CHECK在僅限使用者命名時省略名稱()
    {
        var script = RenderChecks(
            new SqlCheckConstraint("CK__Loan__Status__2A4B", "([Status]>(0))", isSystemNamed: true),
            SqlScriptOptions.Fidelity with { ConstraintNaming = SqlConstraintNaming.OnlyUserNamed });

        Assert.Contains("ALTER TABLE [dbo].[Loan] ADD CHECK ([Status]>(0))", script);
        Assert.DoesNotContain("CK__Loan__Status__2A4B", script);
    }

    // ── 擴充屬性 ──────────────────────────────────────────────────────

    [Fact]
    public void 資料表與資料行的說明寫成sp_addextendedproperty()
    {
        var script = Render(SqlScriptOptions.Fidelity);

        Assert.Contains(
            "EXEC sp_addextendedproperty N'MS_Description', N'借閱主表', " +
            "'SCHEMA', N'dbo', 'TABLE', N'Loan', NULL, NULL",
            script);

        Assert.Contains(
            "EXEC sp_addextendedproperty N'MS_Description', N'書名', " +
            "'SCHEMA', N'dbo', 'TABLE', N'Loan', 'COLUMN', N'Title'",
            script);
    }

    [Fact]
    public void 索引層級的說明用INDEX當level2()
    {
        Assert.Contains(
            "'SCHEMA', N'dbo', 'TABLE', N'Loan', 'INDEX', N'IX_Loan_3'",
            Render(SqlScriptOptions.Fidelity));
    }

    /// <remarks>
    /// 單引號沒有跳脫成兩個的話，那一行會語法錯誤——而說明裡有沒有單引號
    /// 完全看當初是誰寫的。
    /// </remarks>
    [Fact]
    public void 說明裡的單引號跳脫成兩個()
    {
        Assert.Contains("N'借閱人員（Reader''s account）'", Render(SqlScriptOptions.Fidelity));
    }

    [Fact]
    public void 關掉擴充屬性之後一筆都不寫()
    {
        var script = Render(SqlScriptOptions.Fidelity with { IncludeExtendedProperties = false });

        Assert.DoesNotContain("extendedproperty", script);
    }

    /// <remarks>
    /// 同一份指令碼會套到已經有說明的資料庫，而 <c>sp_addextendedproperty</c>
    /// 對已存在的屬性是失敗，不是覆寫。
    /// </remarks>
    [Fact]
    public void 自動判斷模式先查存不存在再決定新增或更新()
    {
        var script = Render(
            SqlScriptOptions.Fidelity with
            {
                ExtendedPropertyProcedure = SqlExtendedPropertyProcedure.AddOrUpdate
            });

        Assert.Contains("IF NOT EXISTS (SELECT 1 FROM sys.fn_listextendedproperty(", script);
        Assert.Contains("EXEC sp_addextendedproperty", script);
        Assert.Contains("EXEC sp_updateextendedproperty", script);

        // 查存不存在與寫入必須帶同一組 level 引數，否則每一個資料行的說明
        // 都會被判斷成「資料表上沒有這個屬性」而走到 add 那一支。
        Assert.Contains(
            "sys.fn_listextendedproperty(N'MS_Description', 'SCHEMA', N'dbo', 'TABLE', N'Loan', 'COLUMN', N'Title')",
            script);
    }

    /// <remarks>
    /// 掛在索引或條件約束上的說明，在那個東西還不存在時執行就是一句錯誤。
    /// </remarks>
    [Fact]
    public void 說明排在索引與條件約束後面()
    {
        var script = Render(SqlScriptOptions.Fidelity);

        Assert.True(
            script.IndexOf("CREATE NONCLUSTERED INDEX [IX_Loan_3]", StringComparison.Ordinal) <
            script.IndexOf("EXEC sp_addextendedproperty", StringComparison.Ordinal));
    }

    // ── 存在性判斷 ────────────────────────────────────────────────────

    [Fact]
    public void 冪等模式在每一種敘述前面包上存在性判斷()
    {
        var script = Render(SqlScriptOptions.Fidelity with
        {
            ExistenceCheck = SqlExistenceCheck.IfNotExists
        });

        Assert.Contains("IF OBJECT_ID(N'[dbo].[Loan]', 'U') IS NULL\nCREATE TABLE", script);
        Assert.Contains(
            "IF NOT EXISTS (SELECT 1 FROM sys.objects WHERE parent_object_id = OBJECT_ID(N'[dbo].[Loan]') AND name = N'PK_Loan')\n" +
            "ALTER TABLE [dbo].[Loan] ADD CONSTRAINT [PK_Loan]",
            script);
        Assert.Contains(
            "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'[dbo].[Loan]') " +
            "AND name = N'IX_Loan_2')\nCREATE UNIQUE NONCLUSTERED INDEX",
            script);
        Assert.Contains(
            "IF NOT EXISTS (SELECT 1 FROM sys.objects WHERE parent_object_id = OBJECT_ID(N'[dbo].[Loan]') AND name = N'CK_Loan_RenewCount')",
            script);
    }

    /// <remarks>
    /// OBJECT_ID 對索引一律回傳 NULL——索引名稱只在它所屬的資料表裡唯一，
    /// 不在結構描述裡。用它包出來的 IF 會永遠成立，第二次執行照樣失敗。
    /// </remarks>
    [Fact]
    public void 索引的判斷問的是sys_indexes而不是OBJECT_ID()
    {
        var script = Render(SqlScriptOptions.Fidelity with
        {
            ExistenceCheck = SqlExistenceCheck.IfNotExists
        });

        Assert.DoesNotContain("OBJECT_ID(N'[dbo].[IX_Loan_2]')", script);
    }

    /// <remarks>
    /// 名稱被省略掉的條件約束本來就重複執行不了，包一層問不出答案的 IF
    /// 只是讓人以為包好了。
    /// </remarks>
    [Fact]
    public void 沒有名稱的條件約束不包存在性判斷()
    {
        var script = RenderChecks(
            new SqlCheckConstraint("CK_Loan_Status", "([Status]>(0))"),
            SqlScriptOptions.Fidelity with
            {
                ExistenceCheck = SqlExistenceCheck.IfNotExists,
                ConstraintNaming = SqlConstraintNaming.Never
            });

        // 資料表本身仍然包得起來（它有名字）；沒有名稱的是那個條件約束。
        Assert.Contains("IF OBJECT_ID(N'[dbo].[Loan]', 'U') IS NULL", script);
        Assert.Contains("\nALTER TABLE [dbo].[Loan] ADD CHECK ([Status]>(0))", script);
        Assert.DoesNotContain("IF NOT EXISTS", script);
    }

    [Fact]
    public void 關掉冪等模式之後一個IF都沒有()
    {
        Assert.DoesNotContain("IF ", Render(SqlScriptOptions.Fidelity));
    }

    // ── 觸發程序 ──────────────────────────────────────────────────────

    /// <remarks>
    /// CREATE TRIGGER 必須是批次裡的第一個敘述，所以即使批次分隔關掉，
    /// 它後面仍然要有一個 GO——沒有的話那份指令碼在 CREATE TABLE 之後就整段
    /// 語法錯誤。
    /// </remarks>
    [Fact]
    public void 觸發程序即使關掉批次分隔也自己一個批次()
    {
        var script = RenderTriggers(
            new SqlTriggerInfo("TR_Loan_Audit", "CREATE TRIGGER dbo.TR_Loan_Audit ON dbo.Loan AFTER INSERT AS SELECT 1;"),
            SqlScriptOptions.Minimal with { IncludeTriggers = true });

        Assert.Contains("CREATE TRIGGER dbo.TR_Loan_Audit", script);
        Assert.Contains("\nGO\nCREATE TRIGGER dbo.TR_Loan_Audit", script);
        Assert.Contains("AS SELECT 1;\nGO\n", script);
    }

    [Fact]
    public void 停用的觸發程序建完之後再停回去()
    {
        var script = RenderTriggers(
            new SqlTriggerInfo(
                "TR_Loan_Audit",
                "CREATE TRIGGER dbo.TR_Loan_Audit ON dbo.Loan AFTER INSERT AS SELECT 1;",
                isDisabled: true));

        Assert.Contains("DISABLE TRIGGER [TR_Loan_Audit] ON [dbo].[Loan]", script);
    }

    /// <remarks>
    /// 那張表在來源上有這個觸發程序，而重建出來的沒有——安靜地少一個是說謊。
    /// </remarks>
    [Fact]
    public void 取不到定義的觸發程序換成一行註解()
    {
        var script = RenderTriggers(new SqlTriggerInfo("TR_Loan_Audit", definition: null));

        Assert.Contains("-- 取不到觸發程序 [TR_Loan_Audit] 的定義", script);
        Assert.Contains("VIEW DEFINITION", script);
    }

    [Fact]
    public void 關掉觸發程序之後一個都不寫()
    {
        var script = RenderTriggers(
            new SqlTriggerInfo("TR_Loan_Audit", "CREATE TRIGGER dbo.TR_Loan_Audit ON dbo.Loan AFTER INSERT AS SELECT 1;"),
            SqlScriptOptions.Fidelity);

        Assert.DoesNotContain("TR_Loan_Audit", script);
    }

    // ── 批次與識別字 ──────────────────────────────────────────────────

    [Fact]
    public void 批次分隔依選項寫出GO()
    {
        Assert.Contains("\nGO\n", Render(SqlScriptOptions.Fidelity));
        Assert.DoesNotContain("GO", Render(SqlScriptOptions.Minimal));
    }

    [Fact]
    public void SET選項依選項寫在最前面()
    {
        Assert.StartsWith("SET ANSI_NULLS ON", Render(SqlScriptOptions.SsmsNative));
        Assert.StartsWith("CREATE TABLE", Render(SqlScriptOptions.Fidelity));
    }

    /// <remarks>
    /// 關掉方括號之後仍然要替保留字加括號——那不是風格，少了它指令碼執行不了。
    /// </remarks>
    [Fact]
    public void 關掉方括號之後保留字仍然加括號()
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table),
                new[]
                {
                    new SqlColumnInfo(1, "Id", "int", false),
                    new SqlColumnInfo(2, "Order", "int", true)
                }));

        var script = TSqlScriptRenderer.Default.Render(structure, Context(SqlScriptOptions.Minimal));

        Assert.Contains("Id int NOT NULL", script);
        Assert.Contains("[Order] int NULL", script);
    }

    [Fact]
    public void 多個物件依序寫進同一份輸出()
    {
        var script = TSqlScriptRenderer.Default.Render(
            new List<SqlObjectStructure> { Simple("Lib_Tag"), Simple("Lib_Reader") },
            Context(SqlScriptOptions.Fidelity));

        Assert.True(
            script.IndexOf("Lib_Tag", StringComparison.Ordinal) <
            script.IndexOf("Lib_Reader", StringComparison.Ordinal));
    }

    [Fact]
    public void 沒有物件時輸出是空的()
    {
        Assert.Equal(
            string.Empty,
            TSqlScriptRenderer.Default.Render(
                Array.Empty<SqlObjectStructure>(), Context(SqlScriptOptions.Fidelity)));
    }

    // ── 資料表型別 ────────────────────────────────────────────────────

    /// <remarks>
    /// 主索引鍵要寫成不具名的內嵌條件約束——CREATE TYPE 的括號裡不收
    /// <c>CONSTRAINT 名稱</c>（資料行的 DEFAULT 也一樣），照資料表那一支搬過來會語法錯誤；
    /// 而 CREATE INDEX 與 ALTER TABLE 對型別都不合法，全部只能寫在括號裡。
    /// </remarks>
    [Fact]
    public void 資料表型別寫成CREATE_TYPE()
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(5, "dbo", "LoanIdList", SqlObjectKind.TableType),
                new[]
                {
                    new SqlColumnInfo(1, "LoanId", "int", false, isPrimaryKey: true),
                    new SqlColumnInfo(2, "CopyNo", "varchar(10)", true, defaultDefinition: "('A')",
                        script: new SqlColumnScriptDetail("varchar", 10, 0, 0, defaultConstraintName: "DF__TT_Loan"))
                }),
            new[]
            {
                // 型別的條件約束一律命名不得，這個名字是引擎自己配的。
                new SqlIndexInfo(1, "PK__LoanIdLi__6E1F6D1A", new[] { new SqlIndexColumn("LoanId") },
                    isPrimaryKey: true, isUnique: true, typeDescription: "CLUSTERED",
                    options: new SqlIndexOptions(ignoreDuplicateKey: true), dataSpace: new SqlDataSpace("PRIMARY", "FG")),
                new SqlIndexInfo(2, "IX_CopyNo", new[] { new SqlIndexColumn("CopyNo") },
                    typeDescription: "NONCLUSTERED"),
                new SqlIndexInfo(3, "UQ__LoanIdLi__1", new[] { new SqlIndexColumn("CopyNo") },
                    isUnique: true, isUniqueConstraint: true, typeDescription: "NONCLUSTERED")
            },
            checkConstraints: new[] { new SqlCheckConstraint("CK__LoanIdLi__1", "([LoanId]>(0))", false, false, true) });

        var script = TSqlScriptRenderer.Default.Render(structure, Context(SqlScriptOptions.Fidelity));

        Assert.Contains("CREATE TYPE [dbo].[LoanIdList] AS TABLE", script);
        Assert.Contains("[LoanId] int NOT NULL,", script);
        Assert.Contains("PRIMARY KEY CLUSTERED ([LoanId]) WITH (IGNORE_DUP_KEY = ON),", script);
        Assert.Contains("[CopyNo] [varchar] (10) NULL DEFAULT ('A'),", script);
        Assert.Contains("INDEX [IX_CopyNo] NONCLUSTERED ([CopyNo]),", script);
        Assert.Contains("UNIQUE NONCLUSTERED ([CopyNo]),", script);
        Assert.Contains("CHECK ([LoanId]>(0))\n)", script);
        Assert.DoesNotContain("CREATE TABLE", script);
        Assert.DoesNotContain("CONSTRAINT", script);

        // 這兩個寫法對型別都不合法；跟在 CREATE TYPE 後面就是一段執行到一半才失敗的指令碼。
        Assert.DoesNotContain("CREATE NONCLUSTERED INDEX", script);
        Assert.DoesNotContain("ALTER TABLE", script);
    }

    /// <remarks>雜湊索引的定義讀不齊；不留一行的話，那份文字看起來就像那個型別沒有這個索引。</remarks>
    [Fact]
    public void 資料表型別寫不出來的索引留一行註解()
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(5, "dbo", "LoanIdList", SqlObjectKind.TableType),
                new[] { new SqlColumnInfo(1, "LoanId", "int", false) }),
            new[]
            {
                new SqlIndexInfo(2, "IX_Hash", new[] { new SqlIndexColumn("LoanId") }, typeDescription: "NONCLUSTERED HASH")
            },
            storage: new SqlTableStorage { SpecialForm = "MEMORY_OPTIMIZED" });

        var script = TSqlScriptRenderer.Default.Render(structure, Context(SqlScriptOptions.Fidelity));

        Assert.Contains("-- 未輸出索引 [IX_Hash]", script);
        Assert.Contains("-- [dbo].[LoanIdList] 是 MEMORY_OPTIMIZED", script);
        Assert.DoesNotContain("INDEX [IX_Hash] NONCLUSTERED", script);
    }

    [Fact]
    public void 沒有索引的資料表型別不留逗號也不加註解()
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(6, "dbo", "TagIdList", SqlObjectKind.TableType),
                new[] { new SqlColumnInfo(1, "TagId", "int", false) }));

        var script = TSqlScriptRenderer.Default.Render(structure, Context(SqlScriptOptions.Fidelity));

        Assert.Contains("[TagId] int NOT NULL\n)", script);
        Assert.DoesNotContain("--", script);
    }

    [Fact]
    public void 沒有條件約束時最後一個資料行不留逗號()
    {
        var script = TSqlScriptRenderer.Default.Render(
            Simple("Lib_Tag"), Context(SqlScriptOptions.Fidelity));

        Assert.Contains("[Id] int NOT NULL\n)", script);
    }

    // ── 模組 ──────────────────────────────────────────────────────────

    [Fact]
    public void 模組依選項寫成CREATE或ALTER()
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(2, "dbo", "usp_LoanFinish", SqlObjectKind.Procedure),
                definition: "CREATE PROCEDURE dbo.usp_LoanFinish AS SELECT 1;"));

        Assert.StartsWith(
            "CREATE PROCEDURE",
            TSqlScriptRenderer.Default.Render(structure, Context(SqlScriptOptions.Fidelity)));

        Assert.StartsWith(
            "ALTER PROCEDURE",
            TSqlScriptRenderer.Default.Render(
                structure,
                Context(SqlScriptOptions.Fidelity with { ModuleStatement = SqlModuleStatement.Alter })));
    }

    /// <remarks>
    /// 同義字與序列沒有 <c>ALTER</c> 的整體寫法，改寫成 ALTER 得到的是一段
    /// 執行到一半才失敗的指令碼。
    /// </remarks>
    [Theory]
    [InlineData(SqlObjectKind.Synonym, "CREATE SYNONYM [dbo].[syn_Loan] FOR [Lib].[dbo].[Loan];")]
    [InlineData(SqlObjectKind.Sequence, "CREATE SEQUENCE [dbo].[seq_LoanNo] AS int;")]
    public void 同義字與序列即使要求ALTER也維持CREATE(SqlObjectKind kind, string definition)
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(new SqlObjectInfo(3, "dbo", "obj", kind), definition: definition));

        var script = TSqlScriptRenderer.Default.Render(
            structure,
            Context(SqlScriptOptions.Fidelity with { ModuleStatement = SqlModuleStatement.Alter }));

        Assert.StartsWith(definition, script);
        Assert.DoesNotContain("ALTER", script);
    }


    /// <summary>
    /// 三組風格各自與存檔的快照逐字相同。
    /// </summary>
    /// <remarks>
    /// 逐字比對而不是「語意等價」：等價沒有辦法自動判定，而排版正是這三組風格
    /// 唯一的差別。快照因此是<b>刻意</b>脆弱的——輸出變了就要有人看過那份 diff，
    /// 確認是想要的改變，再更新檔案。
    ///
    /// 快照只說得出「整份變了」，說不出是哪一個選項變的，所以它不能取代上面
    /// 逐項的那些測試；反過來逐項的測試也蓋不住排版與敘述順序，兩邊都要有。
    /// </remarks>
    [Theory]
    [InlineData(SqlScriptStyle.Fidelity)]
    [InlineData(SqlScriptStyle.SsmsNative)]
    [InlineData(SqlScriptStyle.Minimal)]
    public void 三組風格的輸出與快照逐字相同(SqlScriptStyle style)
    {
        var actual = Normalize(Render(SqlScriptOptions.ForStyle(style)));

        if (ShouldUpdateGoldenFiles)
        {
            File.WriteAllText(GoldenSourcePath(style), actual);
            return;
        }

        var expected = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Golden", FileName(style)));

        Assert.Equal(Normalize(expected), actual);
    }

    /// <summary>
    /// 設了 <c>SQLASSIST_UPDATE_GOLDEN=1</c> 時改成把目前的輸出寫回快照。
    /// </summary>
    /// <remarks>
    /// 手工重產的話，改一次 renderer 就要有人記得三個檔案各要重新貼一次，
    /// 而漏掉的那一個會以「快照不符」的樣子擋在下一次無關的修改上。
    ///
    /// 刻意做成環境變數而不是自動更新：自動更新等於這個測試永遠不會紅，
    /// 而它唯一的用處就是紅給人看。更新完一定要看過 <c>git diff</c>。
    /// </remarks>
    private static bool ShouldUpdateGoldenFiles =>
        Environment.GetEnvironmentVariable("SQLASSIST_UPDATE_GOLDEN") == "1";

    /// <remarks>
    /// 寫回原始碼樹而不是輸出目錄：寫進 <c>bin</c> 的話下一次建置就被覆蓋回去，
    /// 而使用者會以為更新失敗。路徑由這個檔案自己的位置推出來，
    /// 不寫死版本庫的絕對路徑。
    /// </remarks>
    private static string GoldenSourcePath(
        SqlScriptStyle style,
        [CallerFilePath] string callerPath = "") =>
        Path.Combine(Path.GetDirectoryName(callerPath)!, "..", "Golden", FileName(style));

    private static string FileName(SqlScriptStyle style) => "Loan." + style + ".sql";

    /// <remarks>
    /// 快照檔在版本庫裡是 LF，但取出來的那一份要看 git 的設定；比對前統一，
    /// 否則這個測試會在別人的機器上因為換行而整份紅掉。
    /// </remarks>
    private static string Normalize(string text) =>
        text.Replace("\r\n", "\n").Replace("\r", "\n");

    /// <summary>只換掉儲存位置的最小資料表。</summary>
    private static string RenderStorage(SqlTableStorage storage, SqlScriptOptions? options = null)
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table),
                new[] { new SqlColumnInfo(1, "LoanTime", "datetime", false) }),
            storage: storage);

        return TSqlScriptRenderer.Default.Render(
            structure, Context(options ?? SqlScriptOptions.Fidelity));
    }

    /// <summary>只有一個索引、只換掉它的選項的最小資料表。</summary>
    private static string RenderIndexOptions(SqlIndexOptions indexOptions, SqlScriptOptions? options = null)
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table),
                new[] { new SqlColumnInfo(1, "Status", "tinyint", false) }),
            new[]
            {
                new SqlIndexInfo(
                    2,
                    "IX_Loan_Status",
                    new[] { new SqlIndexColumn("Status") },
                    typeDescription: "NONCLUSTERED",
                    options: indexOptions)
            });

        return TSqlScriptRenderer.Default.Render(
            structure, Context(options ?? SqlScriptOptions.Fidelity));
    }

    /// <summary>只掛一個觸發程序的最小資料表。</summary>
    private static string RenderTriggers(SqlTriggerInfo trigger, SqlScriptOptions? options = null)
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table),
                new[] { new SqlColumnInfo(1, "LoanId", "int", false) }),
            triggers: new[] { trigger });

        return TSqlScriptRenderer.Default.Render(
            structure,
            Context(options ?? SqlScriptOptions.Fidelity with { IncludeTriggers = true }));
    }

    /// <summary>只有 CHECK 條件約束的最小資料表，讓期望值短到看得出差別。</summary>
    private static string RenderChecks(SqlCheckConstraint check, SqlScriptOptions? options = null)
    {
        var structure = new SqlObjectStructure(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Loan", SqlObjectKind.Table),
                new[] { new SqlColumnInfo(1, "Status", "tinyint", false) }),
            checkConstraints: new[] { check });

        return TSqlScriptRenderer.Default.Render(
            structure, Context(options ?? SqlScriptOptions.Fidelity));
    }

    private static SqlObjectStructure Simple(string name) =>
        new(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", name, SqlObjectKind.Table),
                new[] { new SqlColumnInfo(1, "Id", "int", false) }));

    private static SqlObjectStructure Computed(bool persisted, bool nullable) =>
        new(
            new SqlObjectDetail(
                new SqlObjectInfo(1, "dbo", "Lib_Reader", SqlObjectKind.Table),
                new[]
                {
                    new SqlColumnInfo(
                        1,
                        "FullName",
                        "nvarchar(200)",
                        nullable,
                        isComputed: true,
                        computedDefinition: "([First]+' '+[Last])",
                        script: new SqlColumnScriptDetail(
                            "nvarchar", 400, 0, 0, isPersisted: persisted))
                }));

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        var index = text.IndexOf(value, StringComparison.Ordinal);

        while (index >= 0)
        {
            count++;
            index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal);
        }

        return count;
    }
}
