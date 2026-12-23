using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SqlAssist.Core.Completion;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Parsing;
using SqlAssist.Core.Snippets;
using SqlAssist.Core.Tests.Completion;
using Xunit;
using SqlAssist.Core.Localization;

namespace SqlAssist.Core.Tests.Snippets;

[Collection(nameof(SqlSuggestionUsageCollection))]
public sealed class SqlSnippetDefaultsTests
{
    [Fact]
    public void 內建JSON有四十九筆且識別碼與捷徑唯一()
    {
        var defaults = SqlSnippetDefaults.Current;

        Assert.Equal(49, defaults.Count);
        Assert.Equal(
            defaults.Count,
            defaults.Snippets.Select(item => item.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(
            defaults.Count,
            defaults.Snippets.Select(item => item.Shortcut).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(defaults.Snippets, snippet =>
        {
            Assert.True(SqlSnippetIdentity.IsValid(snippet.Id), snippet.Id);
            Assert.Equal("builtin." + snippet.Shortcut, snippet.Id); // 識別碼與捷徑不同會讓 override 的鍵難以追蹤。
            Assert.True(SqlSnippetValidation.ValidateShortcut(snippet.Shortcut, out var error), error);
            Assert.False(SqlKeywordCatalog.TryGetCanonical(snippet.Shortcut, out _), snippet.Shortcut);
            Assert.DoesNotContain("$CURSOR$", snippet.Code, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void 內建佔位符由程式碼順序推導且Tab模式至少有一欄()
    {
        foreach (var snippet in SqlSnippetDefaults.Current.Snippets)
        {
            var extracted = SqlSnippetPlaceholders.Extract(snippet.Code);

            Assert.Equal(extracted, snippet.Placeholders.Select(item => item.Id).ToArray());
            Assert.True(Count(snippet.Code, SqlSnippet.CaretMarker) <= 1, snippet.Shortcut);

            if (snippet.ExpansionMode == SqlSnippetExpansionMode.TabStops)
            {
                Assert.NotEmpty(snippet.Placeholders);
            }
        }
    }

    /// <remarks>
    /// 這一族片段的價值來自連線中繼資料，不是靜態骨架：展開出來的那一行只是
    /// 半句話，游標落點必須剛好是「會列出對應物件」的位置，下一次 Tab 才接得
    /// 下去。改成 Tab Stop、或在尾巴多一個字元（分號、括號、換行）都會把這條
    /// 鏈整個切斷，而症狀只是「清單沒有跳出來」，沒有任何錯誤。
    ///
    /// <see cref="CompletionIntent"/> 一起守：<c>ii</c> 落在
    /// <see cref="CompletionTarget.DataSource"/> 還不夠，要
    /// <see cref="CompletionIntent.InsertStatement"/> 才會由
    /// <c>SqlCommitExpander</c> 展開成欄位清單與 <c>VALUES</c>；退化成
    /// <see cref="CompletionIntent.Reference"/> 的話只是把資料表名稱補上去，
    /// 而那與使用者自己打完全一樣。
    /// </remarks>
    [Theory]
    [InlineData("ssf", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("st100", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("st1", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("ssc", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("sd", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("ii", CompletionTarget.DataSource, CompletionIntent.InsertStatement)]
    [InlineData("mg", CompletionTarget.DataSource, CompletionIntent.MergeStatement)]
    [InlineData("ui", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("df", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("ij", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("lj", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("rj", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("fj", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("cj", CompletionTarget.DataSource, CompletionIntent.Reference)]
    [InlineData("ca", CompletionTarget.TableFunction, CompletionIntent.Reference)]
    [InlineData("oa", CompletionTarget.TableFunction, CompletionIntent.Reference)]
    [InlineData("ap", CompletionTarget.Procedure, CompletionIntent.AlterDefinition)]
    [InlineData("af", CompletionTarget.Function, CompletionIntent.AlterDefinition)]
    [InlineData("av", CompletionTarget.View, CompletionIntent.AlterDefinition)]
    [InlineData("atr", CompletionTarget.Trigger, CompletionIntent.AlterDefinition)]
    public void 接續片段展開後落在會列出該類物件的位置(
        string shortcut,
        CompletionTarget target,
        CompletionIntent intent)
    {
        var snippet = Assert.Single(SqlSnippetDefaults.Current.Snippets, item => item.Shortcut == shortcut);
        Assert.Equal(SqlSnippetExpansionMode.Caret, snippet.ExpansionMode);
        Assert.True(snippet.TriggerFollowUp, shortcut);

        var expanded = snippet.Expansion.Text;

        Assert.Equal(expanded.Length, snippet.Expansion.CaretOffset);

        var context = SqlCompletionContextAnalyzer.Analyze(expanded);

        Assert.Equal(target, context.Target);
        Assert.Equal(intent, context.Intent);
    }

    /// <remarks>
    /// 反過來守：<c>triggerFollowUp</c> 少勾一個，那一筆就退化成「插入半句話之後
    /// 什麼都不做」——使用者看到的是一行寫到一半的 SQL 與一個不動的游標。
    /// 上面那份表格漏掉新片段時這裡會失敗。
    /// </remarks>
    [Fact]
    public void 每一筆接續片段都在上面的表格裡()
    {
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ssf", "st100", "st1", "ssc", "sd", "ii", "ui", "df", "mg",
            "ij", "lj", "rj", "fj", "cj", "ca", "oa", "ap", "af", "av", "atr"
        };

        var actual = SqlSnippetDefaults.Current.Snippets
            .Where(item => item.TriggerFollowUp)
            .Select(item => item.Shortcut)
            .ToArray();

        Assert.Equal(covered.OrderBy(item => item, StringComparer.Ordinal), actual.OrderBy(item => item, StringComparer.Ordinal));
    }

    /// <remarks>
    /// 這個 repo 是公開的，識別字本身就是使用者的私有資產。
    /// 內建片段是最容易不小心把真實 schema 名稱帶進來的地方：寫樣板時手邊
    /// 正好開著一份真的指令碼。這裡只認一組通用佔位名稱，要加新的就得先想過。
    /// </remarks>
    [Fact]
    public void 內建片段只用通用的佔位名稱()
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "dbo", "TableName", "ColumnName", "SchemaName", "DatabaseName",
            "ProcedureName", "FunctionName", "ViewName", "IndexName",
            "TargetTable", "SourceTable", "TargetColumn", "SourceColumn",
            "KeyColumn", "UpdateColumn", "InsertColumn", "TempTable",
            "IX_TableName_ColumnName",
            "Value", "Name", "cte", "item_cursor", "t"
        };

        foreach (var snippet in SqlSnippetDefaults.Current.Snippets)
        {
            foreach (var placeholder in snippet.Placeholders)
            {
                // 限定名稱要逐段檢查。dbo.TableName 整串比對時 LooksLikeIdentifier
                // 會因為那個點號判定「不是識別字」而整筆放行——而物件欄位合併之後，
                // 預設值正好都是這個形狀，等於守門對最該守的那一族失效。
                foreach (var part in placeholder.DefaultValue.Split('.'))
                {
                    // 空白、數字、SQL 常值與型別名稱都不是識別字，不必列進白名單。
                    if (part.Length == 0 || !LooksLikeIdentifier(part))
                    {
                        continue;
                    }

                    Assert.True(
                        allowed.Contains(part),
                        $"{snippet.Shortcut} 的 ${placeholder.Id}$ 預設值「{placeholder.DefaultValue}」" +
                        $"裡的「{part}」不在通用佔位名稱清單裡；真實系統的名稱不能進這個 repo。");
                }
            }
        }
    }

    /// <summary>看起來像資料庫識別字（會被誤認成真實名稱）的預設值。</summary>
    private static bool LooksLikeIdentifier(string value)
    {
        if (!char.IsLetter(value[0]) && value[0] != '_')
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!char.IsLetterOrDigit(character) && character != '_')
            {
                return false;
            }
        }

        // 全大寫的是 T-SQL 型別與關鍵字（INT、NULL、TABLE…），那是語言事實。
        return value.ToUpperInvariant() != value;
    }

    [Fact]
    public void CASE捷徑不與關鍵字撞名()
    {
        Assert.DoesNotContain(SqlSnippetDefaults.Current.Snippets, item => item.Shortcut == "case");
        Assert.Contains(SqlSnippetDefaults.Current.Snippets, item => item.Shortcut == "cs");
    }

    [Fact]
    public void 沒有前綴時Snippet不會佔據第一順位()
    {
        var candidates = BuiltInSuggestionCatalog.Create(SqlSnippetDefaults.Current)
            .Concat(new[]
            {
                new SqlSuggestion(
                    "CopyNo",
                    "[CopyNo]",
                    "INT",
                    "CopyNo",
                    SuggestionKind.Column)
            });

        var first = SuggestionListProbe.Sort(candidates.ToArray()).First();

        Assert.NotEqual(SuggestionKind.Snippet, first.Kind);
    }

    [Fact]
    public void 最近使用過的Snippet仍不佔據空前綴首頁()
    {
        SqlSuggestionUsage.Clear();

        try
        {
            var snippet = BuiltInSuggestionCatalog.Create(SqlSnippetDefaults.Current)
                .Single(item => item.DisplayText == "ssf");
            var column = new SqlSuggestion("CopyNo", "CopyNo", "INT", "CopyNo", SuggestionKind.Column);
            SqlSuggestionUsage.Record(snippet);

            Assert.Equal(column, SuggestionListProbe.Sort(new[] { snippet, column }).First());
        }
        finally
        {
            SqlSuggestionUsage.Clear();
        }
    }

    [Fact]
    public void 輸入libr時資料表排在任何Snippet之前()
    {
        var candidates = BuiltInSuggestionCatalog.Create(SqlSnippetDefaults.Current)
            .Concat(new[]
            {
                new SqlSuggestion(
                    "Lib_Reader",
                    "[dbo].[Lib_Reader]",
                    "Table · dbo",
                    "Table Lib_Reader",
                    SuggestionKind.Table,
                    schemaName: "dbo")
            });

        // 語句開頭寫不出資料表名稱；選取清單同時接得了資料表與片段。
        var ranked = SuggestionListProbe.Match(
            candidates,
            SqlCompletionContextAnalyzer.Analyze("SELECT libr"));

        Assert.Equal("Lib_Reader", ranked[0].DisplayText);
    }

    [Fact]
    public void 危險片段只在空前綴首頁隱藏()
    {
        var destructive = BuiltInSuggestionCatalog.Create(SqlSnippetDefaults.Current)
            .Single(item => item.DisplayText == "df");

        var sorted = new[] { destructive };

        Assert.True(SuggestionListProbe.Update(sorted, string.Empty).IsEmpty);
        Assert.Single(SuggestionListProbe.Update(sorted, string.Empty, SuggestionCategorySet.Of(SuggestionCategory.Snippet)).Items);
        Assert.Single(SuggestionListProbe.Update(sorted, "df").Items);
    }

    [Fact]
    public void DDL片段不會混進SELECT欄位位置()
    {
        var filtered = Available("SELECT ");

        Assert.DoesNotContain("ctb", filtered);
        Assert.Contains("cs", filtered);
    }

    /// <remarks>
    /// 四筆 <c>CREATE</c> 模組片段共用同一份註解標頭。各寫一份的症狀是「改了其中
    /// 一份、另外三份還是舊格式」，而那要把四段字串攤開比對才看得出來。
    ///
    /// 標頭本身也守著兩件事：它不含錢字號（否則會多出使用者沒宣告的欄位），
    /// 而且註解不會改變下一格的上下文——後者由
    /// <see cref="可能是名字的欄位打了字才有清單"/> 連帶守住，那幾格分析的正是
    /// 「標頭加上 CREATE …」這一整段。
    /// </remarks>
    [Fact]
    public void 四筆CREATE模組片段共用同一份註解標頭()
    {
        const string header =
            "-- =============================================\n" +
            "-- Author:\t\t\n" +
            "-- Create date: \n" +
            "-- Description:\t\n" +
            "-- =============================================\n";

        foreach (var shortcut in new[] { "cp", "cv", "cf", "ctf" })
        {
            var code = Snippet(shortcut).Code;

            Assert.StartsWith(header, code, StringComparison.Ordinal);
            Assert.DoesNotContain('$', header);
        }
    }

    /// <remarks>
    /// <c>positions</c> 給得太緊的症狀是全靜默的：使用者只覺得「這個片段有時候
    /// 有、有時候沒有」。每一筆都要有一個「一定找得到」的位置守著。
    /// </remarks>
    [Theory]
    // 語句級：語句開頭與 BEGIN…END 區塊裡都要在。曾經只給 StatementStart，
    // 於是 BEGIN 之後（分析器只回報 BlockStart）整批語句片段全部消失。
    [InlineData("SELECT 1;\n", "ssf,st100,st1,ssc,sd,ii,ui,df,mg,cdb,ctb,cv,cp,cf,ctf,cix,at,dt,ap,af,be,bt,ct,rt,ifb,ife,ifne,wl,tc,cur,trn,trr,cte,wcte,wdt,sno,ptt")]
    [InlineData("BEGIN\n    ", "ssf,st100,st1,ssc,sd,ii,ui,df,mg,cdb,ctb,cv,cp,cf,ctf,cix,at,dt,ap,af,be,bt,ct,rt,ifb,ife,ifne,wl,tc,cur,trn,trr,cte,wcte,wdt,sno,ptt")]
    // 運算式級：CASE 在選取清單、逗號之後與述詞裡都要在。
    [InlineData("SELECT ", "cs")]
    [InlineData("SELECT a, ", "cs")]
    [InlineData("SELECT * FROM Loan WHERE ", "cs")]
    [InlineData("SELECT * FROM Loan a INNER JOIN Copy b ON ", "cs")]
    // 資料來源之後：JOIN／APPLY 全家與排序、分組子句。
    [InlineData("SELECT * FROM Loan AS a ", "ij,lj,rj,fj,cj,ca,oa,ob,gb")]
    public void 內建片段在它自然的位置找得到(string prefix, string shortcuts)
    {
        var available = Available(prefix);

        foreach (var shortcut in shortcuts.Split(','))
        {
            Assert.Contains(shortcut, available);
        }
    }

    /// <remarks>
    /// 結構描述與名稱分成兩格的代價是每個物件都要按兩次 Tab，而第一格的答案幾乎
    /// 永遠是 dbo——那一次 Tab 是白按的。合成一格之後，Completion 依設定插進來的
    /// <c>dbo.Lib_Reader</c>、<c>Lib_Reader</c>、<c>[dbo].[Lib_Reader]</c> 三種寫法
    /// 也才填得進同一格（見 <c>SqlInsertionText</c>）；拆成兩格時第三種根本放不下。
    /// </remarks>
    [Fact]
    public void 物件欄位不拆成結構描述與名稱兩格()
    {
        var split = new Regex(@"\$[A-Za-z][A-Za-z0-9]*\$\.\$[A-Za-z]");

        foreach (var snippet in SqlSnippetDefaults.Current.Snippets)
        {
            Assert.False(
                split.IsMatch(snippet.Code),
                $"{snippet.Shortcut} 把結構描述與名稱拆成兩格了；合成一格填完整名稱。");
        }
    }

    /// <remarks>
    /// 這一族欄位的價值來自「Tab 進去就有清單」。清單開不開，由展開文字中這一格
    /// <b>起點之前</b>的那一段決定——樣板把 FROM 換成別的字、或在關鍵字與欄位之間
    /// 多一個字元，清單就靜靜地不再出現，沒有任何錯誤。這裡把那條鏈釘死。
    ///
    /// 分析的是展開後的文字而不是 <c>Code</c>：前面幾格已經填成預設值，
    /// 而使用者在編輯器裡看到的正是那一份。
    /// </remarks>
    [Theory]
    [InlineData("cv", "sourceTable")]
    [InlineData("ctf", "sourceTable")]
    [InlineData("at", "table")]
    [InlineData("dt", "table")]
    [InlineData("ife", "table")]
    [InlineData("ifne", "table")]
    [InlineData("cur", "table")]
    [InlineData("cte", "table")]

    // cix 的資料表格落在 ON 之後。ON 同時是 JOIN 條件的位置，兩者曾經分不出來，
    // 這一格因此長期沒有清單；SqlDdlTarget 補上之後移到這一組。
    [InlineData("cix", "table")]
    public void 物件欄位落在會列出資料來源的位置(string shortcut, string fieldId)
    {
        var context = AnalyzeBeforeField(shortcut, fieldId);

        Assert.Equal(SqlCompletionSlot.Grammar, context.Slot);
        Assert.Equal(CompletionTarget.DataSource, context.Target);
    }

    /// <remarks>
    /// 反過來守：這幾格填的是使用者正要取的<b>新名字</b>，清單裡沒有一項會是對的。
    /// 名稱寫得出結構描述的（<c>ctb</c>、<c>cv</c>、<c>cp</c>、<c>cf</c>）第一段可能是結構描述，見下一個測試。
    /// 彈出來的唯一效果是他順手按下 Enter，剛打的名字被換成別人的資料表。
    ///
    /// 不必為此加旗標：<c>CREATE INDEX</c>、<c>) AS</c> 這些位置分析器
    /// 自己就認得是新名字，打了字也不參與。「什麼時候該有清單」的規則因此只有一份，
    /// 在 <see cref="SqlCompletionPolicy"/>。
    /// </remarks>
    [Theory]
    [InlineData("cix", "index")]
    [InlineData("wdt", "alias")]
    public void 新建物件的名稱欄位不主動開清單(string shortcut, string fieldId)
    {
        var context = AnalyzeBeforeField(shortcut, fieldId);

        Assert.Equal(SqlCompletionSlot.Name, context.Slot);
        Assert.False(SqlCompletionPolicy.Participates(context, triggerAfterCharacters: 1));
    }

    /// <remarks>
    /// <c>ctb</c> 的資料行格是資料行定義的開頭：使用者多半在取新名字，但這一格也接得了
    /// CONSTRAINT、PRIMARY KEY。<c>cdb</c> 的資料庫名稱格同理：<c>CREATE DATABASE</c> 之後也接得了
    /// SCOPED、ENCRYPTION。新物件的名稱格第一段可能是結構描述（<c>dbo.ProcedureName</c>）。CTE 名稱格也接得了
    /// XMLNAMESPACES。
    /// 所以打了字才有清單，而且不預先選中；一進格就開的話，Tab 會把 <c>dbo</c> 提交進整格的預設值。
    /// </remarks>
    [Theory]
    [InlineData("ctb", "column")]
    [InlineData("cdb", "database")]
    [InlineData("ctb", "table")]
    [InlineData("cv", "view")]
    [InlineData("cp", "procedure")]
    [InlineData("cf", "function")]
    [InlineData("ctf", "function")]
    [InlineData("cte", "cte")]
    [InlineData("wcte", "cte")]
    public void 可能是名字的欄位打了字才有清單(string shortcut, string fieldId)
    {
        var context = AnalyzeBeforeField(shortcut, fieldId);

        Assert.Equal(SqlCompletionSlot.MaybeName, context.Slot);
        Assert.False(SqlCompletionPolicy.Participates(context, triggerAfterCharacters: 1));
        Assert.True(SqlCompletionPolicy.UsesSoftSelection(context));
    }

    /// <remarks>
    /// <c>cix</c> 的資料行格與 <c>INSERT (|)</c> 一樣沒有限定字、也推不出目標，
    /// 因此打了字才有清單；打了之後由敘述範圍把 <c>ON</c> 後面那張表交出來。
    /// 這一格曾經連打了字都只列得出整個資料庫的物件——範圍分析不認得
    /// <c>CREATE INDEX … ON</c>，那張表根本不在候選裡。
    /// </remarks>
    [Fact]
    public void 索引的資料行格打了字之後看得到那張表()
    {
        const string sql = "CREATE NONCLUSTERED INDEX IX_TableName_ColumnName\nON dbo.Lib_Reader (C";
        var context = SqlCompletionContextAnalyzer.Analyze(sql, sql.Length);

        Assert.Equal(SqlCompletionSlot.Grammar, context.Slot);

        var source = Assert.Single(context.ScopeSources);

        Assert.Equal("Lib_Reader", source.Table!.ObjectName);
    }

    /// <summary>展開文字中某一格<b>起點</b>那個位置的全文分析結果。</summary>
    private static SqlCompletionContext AnalyzeInField(string shortcut, string fieldId)
    {
        var expansion = Snippet(shortcut).Expansion;
        var field = expansion.Fields.Single(
            item => string.Equals(item.Placeholder.Id, fieldId, StringComparison.Ordinal));

        return SqlCompletionContextAnalyzer.Analyze(expansion.Text, field.Offset);
    }

    /// <summary>展開文字中某一格<b>起點之前</b>那一段的分析結果。</summary>
    private static SqlCompletionContext AnalyzeBeforeField(string shortcut, string fieldId)
    {
        var expansion = Snippet(shortcut).Expansion;
        var field = expansion.Fields.Single(
            item => string.Equals(item.Placeholder.Id, fieldId, StringComparison.Ordinal));

        return SqlCompletionContextAnalyzer.Analyze(expansion.Text.Substring(0, field.Offset));
    }

    private static SqlSnippet Snippet(string shortcut)
    {
        return SqlSnippetDefaults.Current.Snippets.Single(
            item => string.Equals(item.Shortcut, shortcut, StringComparison.Ordinal));
    }

    private static IReadOnlyCollection<string> Available(string prefix)
    {
        return SuggestionContextFilter
            .Filter(
                BuiltInSuggestionCatalog.Create(SqlSnippetDefaults.Current),
                SqlCompletionContextAnalyzer.Analyze(prefix))
            .Where(item => item.Kind == SuggestionKind.Snippet)
            .Select(item => item.DisplayText)
            .ToArray();
    }

    /// <remarks>
    /// 包夾清單就是這一份：包夾命令列出來的內容由「樣板裡有沒有
    /// <c>$surround$</c>」推導，沒有第二份宣告。新增可包夾的片段時要在這裡加一行——
    /// 少了這份清單，把某一格改名或改錯的症狀只是「那一筆從包夾清單裡消失了」，
    /// 而它在建議清單裡看起來完全正常。
    ///
    /// 順序也一起守：包夾清單維持設定檔的順序，所以這一份陣列就是使用者叫出
    /// 包夾清單時看到的順序，第一筆還是預先選起來的那一筆。
    /// <c>cp</c> 排在流程控制那一族之前，因為 DDL 分類在設定檔裡就排在前面。
    /// </remarks>
    [Fact]
    public void 可包夾的內建片段就是這一份清單()
    {
        var shortcuts = SqlSnippetDefaults.Current.Snippets
            .Where(snippet => snippet.CanSurround)
            .Select(snippet => snippet.Shortcut)
            .ToArray();

        Assert.Equal(
            new[] { "cp", "be", "ifb", "ife", "ifne", "wl", "tc", "cur", "trn", "trr", "wcte", "wdt" },
            shortcuts);
    }

    /// <remarks>
    /// 包夾欄位出現兩次的話，選取的內容就會被複製兩份。同名欄位的同步是原生引擎
    /// 用標記做的，而包夾這一格在填進去之後已經不是欄位了，沒有人會替它同步。
    /// </remarks>
    [Fact]
    public void 包夾欄位在樣板裡只出現一次()
    {
        foreach (var snippet in SqlSnippetDefaults.Current.Snippets.Where(item => item.CanSurround))
        {
            Assert.Equal(1, Count(snippet.Code, "$" + SqlSnippetPlaceholders.SurroundId + "$"));
        }
    }

    /// <remarks>
    /// 包夾欄位在展開時是最先要填的那一格，所以它在樣板裡的順序決定了「沒有選取
    /// 時直接展開」的 Tab 路徑。<c>tc</c> 曾經是 <c>tryBody</c> 在前、
    /// <c>catchBody</c> 在後；把前者改名成包夾欄位時若順序跟著換位，展開之後游標
    /// 會先跳到 CATCH 區塊——看起來像片段寫錯，其實是欄位順序。
    /// </remarks>
    [Fact]
    public void 包夾欄位維持在樣板的原順序()
    {
        var tryCatch = SqlSnippetDefaults.Current.Snippets.Single(item => item.Shortcut == "tc");

        Assert.Equal(
            new[] { SqlSnippetPlaceholders.SurroundId, "catchBody" },
            tryCatch.Placeholders.Select(item => item.Id).ToArray());
    }

    /// <remarks>
    /// 包夾的定義就是「這段內容被包進一個區塊裡」。錨點放錯位置（放在 <c>BEGIN</c>
    /// 之前、或放在 <c>END</c> 之後）時，展開出來的文字看起來仍然合理，只是選取的
    /// 內容根本沒有被包起來——那是唯一真正要守的性質，所以直接問配對器。
    ///
    /// 交易是唯一的例外。<see cref="BlockMatcher"/> 刻意不把 <c>BEGIN TRANSACTION</c>
    /// 當成區塊——否則交易開頭會偷走後面的 <c>END</c>——而 <c>trr</c> 的外框正好就是
    /// 一個交易。那一種因此另外認，而不是把這條性質放寬成「前後都有東西」，
    /// 放寬之後錨點掉到樣板尾巴也一樣會通過。
    /// </remarks>
    [Fact]
    public void 包夾之後選取內容確實落在一個區塊或交易裡()
    {
        const string body = "PRINT 'wrapped';";

        foreach (var snippet in SqlSnippetDefaults.Current.Snippets.Where(item => item.CanSurround))
        {
            var text = snippet.WithSurroundText(body).Expansion.Text;
            var offset = text.IndexOf(body, StringComparison.Ordinal);

            Assert.True(offset >= 0, snippet.Shortcut);
            Assert.True(
                new BlockMatcher(text).GetEnclosingBlock(offset) is not null ||
                IsInsideTransaction(text, offset),
                snippet.Shortcut);
        }
    }

    /// <summary>錨點夾在 <c>BEGIN TRANSACTION</c> 與 <c>ROLLBACK</c>／<c>COMMIT</c> 之間。</summary>
    private static bool IsInsideTransaction(string text, int offset)
    {
        return text.IndexOf("BEGIN TRANSACTION", 0, offset, StringComparison.OrdinalIgnoreCase) >= 0 &&
               (text.IndexOf("ROLLBACK TRANSACTION", offset, StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("COMMIT TRANSACTION", offset, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private static int Count(string text, string value)
    {
        var count = 0;
        var offset = 0;

        while ((offset = text.IndexOf(value, offset, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            offset += value.Length;
        }

        return count;
    }

    [Fact]
    public void 英文介面的內建片段取自覆蓋檔且只換文字()
    {
        var english = SqlSnippetDefaults.For(SqlLanguage.Find("en")!);
        var source = SqlSnippetDefaults.For(SqlLanguage.Source);

        Assert.True(english.TryGetById("builtin.ctb", out var table));
        Assert.Equal("Create a table", table.Description);
        Assert.Equal("Table name; can include schema", table.Placeholders.Single(item => item.Id == "table").ToolTip);

        Assert.Equal(source.Snippets.Select(item => item.Id), english.Snippets.Select(item => item.Id));

        foreach (var snippet in english.Snippets)
        {
            Assert.True(source.TryGetById(snippet.Id, out var original));
            Assert.Equal(original.Shortcut, snippet.Shortcut);
            Assert.Equal(original.ExpansionMode, snippet.ExpansionMode);
            Assert.Equal(original.Positions, snippet.Positions);
            Assert.Equal(original.CanSurround, snippet.CanSurround);
            Assert.Equal(original.Placeholders.Select(item => item.Id), snippet.Placeholders.Select(item => item.Id));
        }

        using (SqlText.Use(SqlLanguage.Find("en")!))
        {
            Assert.Same(english, SqlSnippetDefaults.Current);
        }

        Assert.Same(source, SqlSnippetDefaults.Current);
    }
}
