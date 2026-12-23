using System;
using System.Collections.Generic;
using System.Text;
using SqlAssist.Core.Parsing;
using SqlAssist.Core.Scripting;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.ResultGrid;
using static SqlAssist.Metadata.Formatting.TSqlColumnScript;

namespace SqlAssist.Metadata.Formatting;

/// <summary>
/// 把物件結構重建成 T-SQL。
/// </summary>
/// <remarks>
/// 全擴充只有這一份組 <c>CREATE TABLE</c> 的地方。浮動預覽的指令碼分頁與 F12
/// 兩條路徑都走這裡，差別只在傳進來的 <see cref="SqlScriptOptions"/>。
/// 各自組一份的症狀已經發生過：同一張資料表在預覽裡與按下 F12 之後長得不一樣，
/// 而使用者會以為其中一條壞了。
///
/// 每一個選項都收斂成「要不要多寫這幾個字」，不依風格分支：分成三支 <c>if</c>
/// 的話，新增一個選項要改三個地方，而漏掉的那一支不會有任何徵兆。
/// </remarks>
public sealed class TSqlScriptRenderer : ISqlScriptRenderer
{
    /// <summary>共用實例；這個型別沒有狀態。</summary>
    public static readonly TSqlScriptRenderer Default = new();

    public string Format => "sql";

    public string Render(IReadOnlyList<SqlObjectStructure> objects, SqlScriptContext context)
    {
        if (objects is null)
        {
            throw new ArgumentNullException(nameof(objects));
        }

        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        var statements = new List<Statement>();
        AppendHeaderComment(statements, context);

        foreach (var structure in objects)
        {
            AppendObject(statements, structure, context);
        }

        return Join(statements, context);
    }

    /// <summary>
    /// 檔頭註解：這份指令碼從哪裡來、什麼時候產生的、用哪一組風格。
    /// </summary>
    /// <remarks>
    /// 存檔之後看得出來源是這份文字唯一的用處。少了它，一個資料夾裡的十份
    /// <c>CREATE TABLE</c> 分不出是從測試機還是正式機抓的——而那正是有人會照著
    /// 執行一次的情形。
    ///
    /// 查不到的欄位整行不寫，不留一行「來源：（未知）」：那一行沒有帶任何資訊，
    /// 只是讓檔頭長一點。
    /// </remarks>
    private static void AppendHeaderComment(List<Statement> statements, SqlScriptContext context)
    {
        if (!context.Options.IncludeHeaderComment)
        {
            return;
        }

        var builder = new StringBuilder();
        AppendCommentLine(builder, context, ScriptText.HeaderSource, JoinSource(context));
        AppendCommentLine(builder, context, ScriptText.HeaderGeneratedAt, context.GeneratedAt?.ToString("u"));
        AppendCommentLine(builder, context, ScriptText.HeaderTool, context.ToolVersion);
        AppendCommentLine(builder, context, ScriptText.HeaderStyle, context.Options.Style.ToString());

        if (builder.Length > 0)
        {
            statements.Add(new Statement(builder.ToString().TrimEnd(), batched: false));
        }
    }

    private static string? JoinSource(SqlScriptContext context)
    {
        if (context.ServerName is not { Length: > 0 } server)
        {
            return context.DatabaseName;
        }

        return context.DatabaseName is { Length: > 0 } database ? server + "." + database : server;
    }

    private static void AppendCommentLine(
        StringBuilder builder,
        SqlScriptContext context,
        Func<object?, string> line,
        string? value)
    {
        if (value is { Length: > 0 })
        {
            SqlScriptComment.AppendLine(builder, line(value), context.NewLine);
        }
    }

    /// <summary>
    /// 健檢的發現，寫成這個物件前面的一段註解。
    /// </summary>
    /// <remarks>
    /// 排在物件的第一個敘述之前而不是整份的最前面：多物件時每一張表的發現要跟著
    /// 自己那張表，否則一份三十張表的指令碼開頭會是一整頁分不出屬於誰的警告。
    ///
    /// 這一段不參與批次分隔——全是註解的東西後面接一個 <c>GO</c> 沒有意義。
    /// </remarks>
    private static void AppendAnalyzerComments(
        List<Statement> statements,
        SqlObjectStructure structure,
        SqlScriptContext context)
    {
        if (!context.Options.IncludeAnalyzerComments || context.Analyzer is not { } analyzer)
        {
            return;
        }

        var findings = analyzer.Analyze(structure);

        if (findings.Count == 0)
        {
            return;
        }

        var builder = new StringBuilder();

        foreach (var finding in findings)
        {
            SqlScriptComment.AppendLine(builder, finding.Describe(), context.NewLine);
        }

        statements.Add(new Statement(builder.ToString().TrimEnd(), batched: false));
    }

    /// <summary>一個敘述，以及它算不算一個要用 <c>GO</c> 隔開的批次。</summary>
    /// <remarks>
    /// 資料不齊時輸出的那一整段註解<b>不</b>算：後面接一個 <c>GO</c> 雖然合法，
    /// 卻讓「這份輸出從頭到尾都是註解」不再成立，而那正是那一段唯一的保證。
    ///
    /// <see cref="RequiresBatch"/> 是另一回事：那幾種敘述<b>必須</b>自己一個批次，
    /// 語言規定如此。批次分隔關掉時它們仍然要有 <c>GO</c>，否則那份指令碼根本
    /// 執行不了——可執行性不是風格偏好。
    /// </remarks>
    private readonly struct Statement
    {
        public Statement(string text, bool batched, bool requiresBatch = false)
        {
            Text = text;
            Batched = batched;
            RequiresBatch = requiresBatch;
        }

        public string Text { get; }

        public bool Batched { get; }

        /// <summary><c>CREATE TRIGGER</c> 這一族：語言規定它必須是批次裡的第一個敘述。</summary>
        public bool RequiresBatch { get; }
    }

    /// <summary>單一物件；多物件是它的清單版本。</summary>
    public string Render(SqlObjectStructure structure, SqlScriptContext context) =>
        Render(new[] { structure ?? throw new ArgumentNullException(nameof(structure)) }, context);

    private static void AppendObject(List<Statement> statements, SqlObjectStructure structure, SqlScriptContext context)
    {
        // 資料不齊時整段換成註解，不輸出半份可以執行的東西：少了資料行的
        // CREATE TABLE 只剩一對空括號，卻仍然貼得上去。判斷與說明只有模型那一份。
        if (structure.TryBuildUnavailableScript(out var unavailable))
        {
            statements.Add(new Statement(unavailable, batched: false));
            return;
        }

        // 條件約束在健檢之前接走：健檢看的是一整張資料表（哪一個資料行沒有索引、
        // 哪一條規則擋不住什麼），而這一份結構上一個資料行都沒有——跑出來的發現
        // 會掛在一個不是它的物件上。
        if (structure.Object.Kind == SqlObjectKind.Constraint)
        {
            AppendConstraint(statements, structure, context);
            return;
        }

        AppendAnalyzerComments(statements, structure, context);

        // SET 選項在這裡加，不在下面三支各加一次：漏掉其中一支的症狀是同一份
        // 指令碼裡有的物件前面有那兩行、有的沒有，而那不是任何一個選項說的。
        AppendSetOptions(statements, context.Options, structure.Storage);

        if (structure.Object.Kind.ScriptsFromDefinition())
        {
            AppendModule(statements, structure, context);
            return;
        }

        if (structure.Object.Kind == SqlObjectKind.TableType)
        {
            AppendTableType(statements, structure, context);
            return;
        }

        AppendTable(statements, structure, context);
    }

    private static void AppendTable(List<Statement> statements, SqlObjectStructure structure, SqlScriptContext context)
    {
        var options = context.Options;
        var name = QualifiedName(structure.Object, options);

        AppendUnscriptedTraits(statements, structure, name, context);
        statements.Add(new Statement(BuildCreateTable(structure, context, name), batched: true));

        if (options.PrimaryKeyPlacement == SqlConstraintPlacement.SeparateStatement &&
            structure.PrimaryKey is { } primaryKey)
        {
            statements.Add(new Statement(BuildConstraint(primaryKey, name, context), batched: true));
        }

        if (options.IncludeIndexes)
        {
            foreach (var index in structure.Indexes)
            {
                if (index.IsPrimaryKey)
                {
                    continue;
                }

                if (index.IsUniqueConstraint)
                {
                    if (options.UniqueConstraintPlacement == SqlConstraintPlacement.SeparateStatement)
                    {
                        statements.Add(new Statement(BuildConstraint(index, name, context), batched: true));
                    }

                    continue;
                }

                if (index.Form == SqlIndexForm.Other)
                {
                    AppendUnsupportedIndex(statements, index, context);
                    continue;
                }

                statements.Add(new Statement(BuildCreateIndex(index, name, context), batched: true));
            }
        }

        if (options.IncludeCheckConstraints)
        {
            foreach (var check in structure.CheckConstraints)
            {
                AppendCheckConstraint(statements, check, name, context);
            }
        }

        if (options.IncludeForeignKeys)
        {
            foreach (var foreignKey in structure.ForeignKeys)
            {
                AppendForeignKey(statements, foreignKey, name, context);
            }
        }

        AppendDisabledIndexes(statements, structure, name, context);
        AppendSystemVersioning(statements, structure.Storage.SystemVersioning, name, context);
        AppendTriggers(statements, structure, context);
        AppendExtendedProperties(statements, structure, context);
    }

    /// <summary>停用的索引；主索引鍵與唯一條件約束背後的那一個也算。</summary>
    /// <remarks>
    /// 全部排在索引與外來鍵都建完之後：叢集索引一停用，整張表就讀不到，接著的 <c>CREATE INDEX</c>
    /// 與 <c>ADD FOREIGN KEY</c> 都會失敗。
    /// </remarks>
    private static void AppendDisabledIndexes(
        List<Statement> statements,
        SqlObjectStructure structure,
        string name,
        SqlScriptContext context)
    {
        foreach (var index in structure.Indexes)
        {
            if (index.Options.IsDisabled &&
                (index.IsPrimaryKey || (context.Options.IncludeIndexes && index.Form != SqlIndexForm.Other)))
            {
                statements.Add(new Statement(BuildDisableIndex(index, name, context), batched: true));
            }
        }
    }

    /// <summary>寫不進 <c>CREATE TABLE</c> 的特性寫成註解，放在它前面。</summary>
    /// <remarks>
    /// 照著執行會多出一張看起來相同、行為不同的一般資料表，所以要在執行之前就看得到，
    /// 不能只是少幾個字。
    /// </remarks>
    private static void AppendUnscriptedTraits(
        List<Statement> statements,
        SqlObjectStructure structure,
        string name,
        SqlScriptContext context)
    {
        var builder = new StringBuilder();

        if (structure.Storage.SpecialForm is { } form)
        {
            SqlScriptComment.AppendLine(builder, ScriptText.TableFormUnsupported(name, form), context.NewLine);
        }

        foreach (var column in structure.Columns)
        {
            if (column.Script.IsProtected && FindProtection(structure, column) is null)
            {
                SqlScriptComment.AppendLine(
                    builder,
                    ScriptText.ColumnProtectionUnknown(Identifier(column.Name, context.Options)),
                    context.NewLine);
            }
        }

        if (builder.Length > 0)
        {
            statements.Add(new Statement(builder.ToString(), batched: false));
        }
    }

    /// <summary>把系統設定版本接回歷程記錄資料表。</summary>
    /// <remarks>
    /// 獨立成敘述而不寫在 <c>CREATE TABLE</c> 的 <c>WITH</c> 裡：開啟時主索引鍵必須已經在，
    /// 而那個條件約束在多數風格裡是後面的另一個敘述。
    /// </remarks>
    private static void AppendSystemVersioning(
        List<Statement> statements,
        SqlSystemVersioning? versioning,
        string tableName,
        SqlScriptContext context)
    {
        if (versioning is null)
        {
            return;
        }

        var options = context.Options;
        var builder = new StringBuilder();
        builder.Append("ALTER TABLE ").Append(tableName).Append(" SET (SYSTEM_VERSIONING = ON (HISTORY_TABLE = ")
            .Append(Identifier(versioning.HistorySchemaName, options)).Append('.')
            .Append(Identifier(versioning.HistoryTableName, options));

        if (versioning.RetentionPeriod is { } period)
        {
            builder.Append(", HISTORY_RETENTION_PERIOD = ").Append(period).Append(' ').Append(versioning.RetentionUnit);
        }

        builder.Append("))");
        statements.Add(new Statement(
            Complete(
                builder,
                "OBJECTPROPERTY(OBJECT_ID(" + SqlValueLiteral.Text(tableName) + "), 'TableTemporalType') = 0",
                context),
            batched: true));
    }

    /// <summary>
    /// 觸發程序：定義原文，停用時再停回去。
    /// </summary>
    /// <remarks>
    /// 每一個都必須自己一個批次，語言規定 <c>CREATE TRIGGER</c> 是批次裡的第一個
    /// 敘述——所以即使批次分隔關掉，它們後面仍然會有一個 <c>GO</c>。沒有的話，
    /// 那份指令碼在 <c>CREATE TABLE</c> 之後就整段語法錯誤，而使用者看到的是
    /// 「這個工具產不出能跑的東西」。
    ///
    /// 定義取不到的（加密、沒有 <c>VIEW DEFINITION</c> 權限、CLR 實作）換成一行註解，
    /// 不是安靜地少一個：那張表在來源上有這個觸發程序，而重建出來的沒有。
    /// </remarks>
    private static void AppendTriggers(
        List<Statement> statements,
        SqlObjectStructure structure,
        SqlScriptContext context)
    {
        if (!context.Options.IncludeTriggers)
        {
            return;
        }

        var options = context.Options;
        var tableName = QualifiedName(structure.Object, options);

        foreach (var trigger in structure.Triggers)
        {
            if (!trigger.CanScript)
            {
                var unavailable = new StringBuilder();
                var name = Identifier(trigger.Name, options);
                SqlScriptComment.AppendLine(unavailable,
                    trigger.Implementation.HasTransactSqlBody()
                        ? ScriptText.TriggerUnavailable(name)
                        : ScriptText.TriggerClr(name),
                    context.NewLine);
                statements.Add(new Statement(unavailable.ToString(), batched: false));
                continue;
            }

            statements.Add(new Statement(trigger.Definition!, batched: true, requiresBatch: true));

            if (!trigger.IsDisabled)
            {
                continue;
            }

            var disable = new StringBuilder();
            disable.Append("DISABLE TRIGGER ").Append(Identifier(trigger.Name, options))
                .Append(" ON ").Append(tableName);
            statements.Add(new Statement(Terminate(disable, options).ToString(), batched: true));
        }
    }

    /// <summary>
    /// 單獨一個條件約束：父物件上的那一句 <c>ALTER TABLE … ADD CONSTRAINT</c>。
    /// </summary>
    /// <remarks>
    /// 四種寫法一個字都不另外組，全部走資料表那條路徑上既有的那幾支——同一個
    /// 外來鍵在「整張表的指令碼」與「只要這一條」兩個表面上必須一模一樣，
    /// 而另組一份的症狀是其中一邊漏掉 <c>ON DELETE</c> 或索引選項。
    ///
    /// <c>SET</c> 選項照樣寫，而且取<b>父物件</b>的那一份：<c>CHECK</c> 的運算式與
    /// 計算資料行一樣受那兩個選項影響，建立當時的值只有父物件的儲存資訊說得出來。
    ///
    /// 名稱一律寫出來（<see cref="SqlConstraintNaming.Always"/>），即使風格說要省略
    /// 系統配的名稱：使用者要的就是這一個名字的定義，省掉它之後交出去的是一段
    /// 「某個沒有名字的條件約束」，而那一段貼上去會由引擎再配一個新名字。
    /// </remarks>
    private static void AppendConstraint(
        List<Statement> statements,
        SqlObjectStructure structure,
        SqlScriptContext context)
    {
        // 這兩道由 SqlObjectStructure.CheckAvailability 保證：父物件在、名稱找得到，
        // 不然上面的 TryBuildUnavailableScript 已經整段換成註解了。
        var parent = structure.Parent!;
        var match = parent.FindConstraint(structure.Object.Name);
        var named = context.WithOptions(context.Options with { ConstraintNaming = SqlConstraintNaming.Always });
        var options = named.Options;
        var tableName = QualifiedName(parent.Object, options);

        AppendSetOptions(statements, options, parent.Storage);

        switch (match.Form)
        {
            case SqlConstraintForm.Check:
                AppendCheckConstraint(statements, match.Check!, tableName, named);
                return;

            case SqlConstraintForm.Key:
                statements.Add(new Statement(BuildConstraint(match.Index!, tableName, named), batched: true));
                return;

            case SqlConstraintForm.ForeignKey:
                AppendForeignKey(statements, match.ForeignKey!, tableName, named);
                return;

            default:
                statements.Add(new Statement(BuildDefaultConstraint(match.Column!, tableName, named), batched: true));
                return;
        }
    }

    /// <summary>
    /// 一個 <c>DEFAULT</c> 條件約束，寫成獨立的 <c>ALTER TABLE</c>。
    /// </summary>
    /// <remarks>
    /// 資料表那條路徑把它寫在資料行定義的尾巴（<see cref="AppendDefault"/>），
    /// 而單獨一個條件約束沒有資料行可以掛，只能走 <c>FOR 資料行</c> 這個寫法。
    /// 兩支的共同部分（要不要寫名稱、運算式從哪裡來）仍然共用同一組欄位與同一份
    /// <see cref="AppendConstraintName"/>。
    /// </remarks>
    private static string BuildDefaultConstraint(
        SqlColumnInfo column,
        string tableName,
        SqlScriptContext context)
    {
        var options = context.Options;
        var builder = new StringBuilder();
        builder.Append("ALTER TABLE ").Append(tableName).Append(" ADD ");
        AppendConstraintName(builder, column.Script.DefaultConstraintName, column.Script.DefaultIsSystemNamed, options);
        builder.Append("DEFAULT ").Append(column.DefaultDefinition)
            .Append(" FOR ").Append(Identifier(column.Name, options));
        return Complete(
            builder,
            ConstraintMissing(column.Script.DefaultConstraintName, column.Script.DefaultIsSystemNamed, tableName, options),
            context);
    }

    private static void AppendCheckConstraint(
        List<Statement> statements,
        SqlCheckConstraint check,
        string tableName,
        SqlScriptContext context) =>
        AppendRuleConstraint(
            statements,
            check,
            check.IsNotForReplication ? "CHECK NOT FOR REPLICATION " + check.Definition : "CHECK " + check.Definition,
            withNoCheck: false,
            tableName,
            context);

    private static void AppendForeignKey(
        List<Statement> statements,
        SqlForeignKeyInfo foreignKey,
        string tableName,
        SqlScriptContext context) =>
        AppendRuleConstraint(
            statements,
            foreignKey,
            ForeignKeyBody(foreignKey, context.Options),
            context.Options.ForeignKeysWithNoCheck,
            tableName,
            context);

    /// <summary>
    /// 一個 <c>CHECK</c> 或外來鍵條件約束，停用時多一個敘述把它停回去。
    /// </summary>
    /// <remarks>
    /// 停用的條件約束連建立時都要 <c>WITH NOCHECK</c>：<c>ALTER TABLE</c> 預設
    /// 會拿現有的資料驗一次，而那些資料正是當初讓它被停用的原因。
    /// </remarks>
    /// <param name="body">條件約束名稱之後的那一段。</param>
    /// <param name="withNoCheck">啟用中的也不驗既有資料。</param>
    private static void AppendRuleConstraint(
        List<Statement> statements,
        SqlRuleConstraint constraint,
        string body,
        bool withNoCheck,
        string tableName,
        SqlScriptContext context)
    {
        var options = NamingOptions(constraint.IsDisabled, context.Options);
        var builder = new StringBuilder();
        builder.Append("ALTER TABLE ").Append(tableName)
            .Append(constraint.IsDisabled || withNoCheck ? " WITH NOCHECK ADD " : " ADD ");
        AppendConstraintName(builder, constraint.Name, constraint.IsSystemNamed, options);
        builder.Append(body);
        statements.Add(new Statement(
            Complete(builder, ConstraintMissing(constraint.Name, constraint.IsSystemNamed, tableName, options), context),
            batched: true));

        if (!constraint.IsDisabled)
        {
            return;
        }

        var disable = new StringBuilder();
        disable.Append("ALTER TABLE ").Append(tableName)
            .Append(" NOCHECK CONSTRAINT ").Append(Identifier(constraint.Name, options));
        statements.Add(new Statement(Terminate(disable, options).ToString(), batched: true));
    }

    /// <remarks>
    /// 排在最後，而且一定要排在索引與條件約束後面：掛在索引或條件約束上的說明，
    /// 在那個東西還不存在時執行就是一句錯誤。
    /// </remarks>
    private static void AppendExtendedProperties(
        List<Statement> statements,
        SqlObjectStructure structure,
        SqlScriptContext context)
    {
        if (!context.Options.IncludeExtendedProperties || structure.ExtendedProperties.Count == 0)
        {
            return;
        }

        var targets = ExtendedPropertyTargets(structure, context.Options);
        foreach (var property in structure.ExtendedProperties)
        {
            if (property.Level != SqlExtendedPropertyLevel.Table &&
                (property.TargetName is null || !targets.TryGetValue(property.Level, out var names) ||
                    !names.Contains(property.TargetName)))
            {
                var skipped = new StringBuilder();
                SqlScriptComment.AppendLine(skipped,
                    ScriptText.ExtendedPropertySkipped(property.Name, property.TargetName), context.NewLine);
                statements.Add(new Statement(skipped.ToString(), batched: false));
                continue;
            }

            statements.Add(new Statement(
                SqlExtendedPropertyScript.Build(
                    property,
                    structure.Object.SchemaName,
                    structure.Object.Name,
                    context.Options,
                    context.NewLine),
                batched: true));
        }
    }

    private static Dictionary<SqlExtendedPropertyLevel, HashSet<string>> ExtendedPropertyTargets(
        SqlObjectStructure structure, SqlScriptOptions options)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var indexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var constraints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in structure.Columns)
        {
            columns.Add(column.Name);
            if (!string.IsNullOrWhiteSpace(column.DefaultDefinition) &&
                RetainsConstraintName(column.Script.DefaultConstraintName, column.Script.DefaultIsSystemNamed, options))
            {
                constraints.Add(column.Script.DefaultConstraintName!);
            }
        }
        foreach (var index in structure.Indexes)
        {
            if ((!index.IsPrimaryKey && (!options.IncludeIndexes || index.Form == SqlIndexForm.Other)) ||
                ((index.IsPrimaryKey || index.IsUniqueConstraint) && !RetainsConstraintName(index.Name, index.IsSystemNamed, NamingOptions(index.Options.IsDisabled, options))))
            {
                continue;
            }
            indexes.Add(index.Name);
            if (index.IsPrimaryKey || index.IsUniqueConstraint)
            {
                constraints.Add(index.Name);
            }
        }
        foreach (var check in structure.CheckConstraints)
        {
            if (options.IncludeCheckConstraints && RetainsConstraintName(check.Name, check.IsSystemNamed, NamingOptions(check.IsDisabled, options)))
            {
                constraints.Add(check.Name);
            }
        }
        foreach (var key in structure.ForeignKeys)
        {
            if (options.IncludeForeignKeys && RetainsConstraintName(key.Name, key.IsSystemNamed, NamingOptions(key.IsDisabled, options)))
            {
                constraints.Add(key.Name);
            }
        }
        // 只建一次輸出目標集合，避免每筆擴充屬性重掃全部欄位與索引。
        return new Dictionary<SqlExtendedPropertyLevel, HashSet<string>>
        {
            [SqlExtendedPropertyLevel.Column] = columns,
            [SqlExtendedPropertyLevel.Index] = indexes,
            [SqlExtendedPropertyLevel.Constraint] = constraints
        };
    }

    /// <summary>模組、同義字與序列：定義原文就是它的指令碼。</summary>
    /// <remarks>
    /// 只有模組改寫得成 <c>ALTER</c>。同義字與序列沒有 <c>ALTER</c> 的整體寫法，
    /// <c>ALTER SEQUENCE</c> 則改不了型別，所以它們一律維持 <c>CREATE</c>——
    /// 改寫的判斷交給 <see cref="SqlModuleScript.TryConvertCreateToAlter"/>，
    /// 它認不出開頭的關鍵字時回報失敗，於是原樣保留。
    ///
    /// 改寫一定要在<b>定義本身</b>上做，不能等整份組完再改：SET 選項開著時
    /// 那一份的開頭是 <c>SET ANSI_NULLS ON</c>，改寫會一律失敗而沒有任何徵兆。
    /// </remarks>
    private static void AppendModule(
        List<Statement> statements,
        SqlObjectStructure structure,
        SqlScriptContext context)
    {
        var definition = structure.Definition!;

        statements.Add(new Statement(
            context.Options.ModuleStatement == SqlModuleStatement.Alter &&
            structure.Object.Kind.IsModule() &&
            SqlModuleScript.TryConvertCreateToAlter(definition, out var altered)
                ? altered
                : definition,
            batched: true, requiresBatch: structure.Object.Kind.IsModule()));
    }

    /// <remarks>
    /// 這兩行不是裝飾：計算資料行、篩選索引與索引檢視對這兩個選項的值有要求，
    /// 少了它們的 <c>CREATE TABLE</c> 在某些連線設定下會直接失敗。
    ///
    /// <see cref="SqlSetOptionOutput.FromCatalog"/> 依 <c>sys.tables</c> 反推建立
    /// 當時的值，而不是一律寫 <c>ON</c>：一張在 <c>OFF</c> 之下建起來的資料表，
    /// 用 <c>ON</c> 重建可能直接失敗——而失敗還算好的，計算資料行的運算式在兩種
    /// 設定下算出不同結果才是真的難查。
    /// </remarks>
    private static void AppendSetOptions(
        List<Statement> statements,
        SqlScriptOptions options,
        SqlTableStorage storage)
    {
        if (options.SetOptions == SqlSetOptionOutput.None)
        {
            return;
        }

        var fromCatalog = options.SetOptions == SqlSetOptionOutput.FromCatalog;
        var ansiNulls = !fromCatalog || storage.UsesAnsiNulls;
        var quotedIdentifier = !fromCatalog || storage.UsesQuotedIdentifier;

        statements.Add(new Statement("SET ANSI_NULLS " + OnOff(ansiNulls), batched: true));
        statements.Add(new Statement("SET QUOTED_IDENTIFIER " + OnOff(quotedIdentifier), batched: true));
    }

    private static string OnOff(bool value) => value ? "ON" : "OFF";

    private static string BuildCreateTable(SqlObjectStructure structure, SqlScriptContext context, string name)
    {
        var options = context.Options;
        var builder = new StringBuilder(EstimateCapacity(structure));
        builder.Append("CREATE TABLE ").Append(name);
        AppendOpenBrace(builder, context);
        AppendColumns(builder, structure, context, BuildInlineConstraints(structure, context));
        builder.Append(')');
        AppendDataSpace(builder, structure.Storage.DataSpace, options);
        AppendTextImageOn(builder, structure.Storage, options);

        if (options.IncludeNonDefaultIndexOptions &&
            SqlIndexOptions.DescribeCompression(structure.Storage.HeapCompression) is { } compression)
        {
            builder.Append(" WITH (").Append(compression).Append(')');
        }

        return Complete(builder, TableMissing(name), context);
    }

    /// <summary>
    /// <c>ON [檔案群組]</c>，或分割配置的 <c>ON [配置]([資料行])</c>。
    /// </summary>
    /// <remarks>
    /// 兩者在 <c>sys.data_spaces</c> 裡是同一張表、同一個名稱欄位，寫出來的 T-SQL
    /// 卻完全不同。分割配置查不到分割資料行時整段不寫：只寫 <c>ON [ps_Loan]</c>
    /// 是語法錯誤，而少一個 <c>ON</c> 子句只是讓它落到預設檔案群組——
    /// 兩者都不對，但後者至少執行得起來。
    /// </remarks>
    private static void AppendDataSpace(
        StringBuilder builder,
        SqlDataSpace? dataSpace,
        SqlScriptOptions options)
    {
        if (dataSpace is null || !options.IncludeFilegroup)
        {
            return;
        }

        if (!dataSpace.IsPartitionScheme)
        {
            builder.Append(" ON ").Append(Identifier(dataSpace.Name, options));
            return;
        }

        if (!options.IncludePartitionScheme || dataSpace.PartitionColumnName is null)
        {
            return;
        }

        builder.Append(" ON ").Append(Identifier(dataSpace.Name, options))
            .Append('(').Append(Identifier(dataSpace.PartitionColumnName, options)).Append(')');
    }

    /// <remarks>
    /// 有沒有 LOB 資料行一律問 <c>lob_data_space_id</c>，不要自己掃資料行的型別：
    /// <c>xml</c>、CLR 型別與 <c>varchar(max)</c> 都算，漏一種就是一份與來源
    /// 不同的資料表。
    ///
    /// 從屬於 <see cref="SqlScriptOptions.IncludeFilegroup"/>：<c>TEXTIMAGE_ON</c>
    /// 指的也是一個檔案群組，關掉「寫出檔案群組」卻留著它，得到的是一份指名了
    /// 半個儲存位置的指令碼——而那個檔案群組在目的地不一定存在。
    /// </remarks>
    private static void AppendTextImageOn(
        StringBuilder builder,
        SqlTableStorage storage,
        SqlScriptOptions options)
    {
        if (options.IncludeFilegroup &&
            options.IncludeTextImageOn &&
            storage.LobFilegroupName is { Length: > 0 } lob)
        {
            builder.Append(" TEXTIMAGE_ON ").Append(Identifier(lob, options));
        }
    }

    /// <summary>
    /// 補上結尾字元；選項要求時在敘述前面包一層存在性判斷，讓整份指令碼可以重複執行。
    /// </summary>
    /// <remarks>
    /// 模組（程序、函式、觸發程序、檢視）<b>不</b>包：那幾種必須是批次裡的第一個
    /// 敘述，包進 <c>IF</c> 之後就不是了，只能改走 <c>EXEC('CREATE …')</c> 的
    /// 動態 SQL——而那會把定義原文變成一個字串，裡面的單引號要全部跳脫，
    /// 存回去的定義從此與來源不同。真的要那個效果的是 <c>CREATE OR ALTER</c>，
    /// 而它是版本相依的另一件事。
    ///
    /// 沒有名稱可以問的條件約束（選項省略了系統配的名稱）也不包：那時本來就
    /// 重複執行不了，包一層問不出答案的 <c>IF</c> 只是讓人以為包好了。
    /// </remarks>
    /// <param name="missing">東西還不在的條件；null 表示沒有名稱可以問。</param>
    private static string Complete(StringBuilder builder, string? missing, SqlScriptContext context)
    {
        var statement = Terminate(builder, context.Options).ToString();
        return missing is not null && context.Options.ExistenceCheck == SqlExistenceCheck.IfNotExists
            ? "IF " + missing + context.NewLine + statement
            : statement;
    }

    private static string TableMissing(string quotedName) =>
        "OBJECT_ID(" + SqlValueLiteral.Text(quotedName) + ", 'U') IS NULL";

    /// <remarks>
    /// 索引名稱只在它所屬的資料表裡唯一，不在結構描述裡，所以問不了
    /// <c>OBJECT_ID</c>——那個函式對索引一律回傳 NULL，包出來的 <c>IF</c>
    /// 會永遠成立，於是第二次執行照樣失敗。
    /// </remarks>
    private static string IndexMissing(string indexName, string tableName) =>
        "NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(" +
        SqlValueLiteral.Text(tableName) + ") AND name = " +
        SqlValueLiteral.Text(indexName) + ")";

    /// <summary><c>WITH (…)</c>，只有與預設值不同的那幾個選項。</summary>
    /// <remarks>
    /// 「預設值是什麼」由 <see cref="SqlIndexOptions.DescribeNonDefaults"/> 一份說了算：
    /// 排版這一層也記一份的話，其中一份忘了某個選項的預設值，那個選項就會在
    /// 每一份指令碼裡出現。
    /// </remarks>
    private static void AppendIndexOptions(
        StringBuilder builder,
        SqlIndexInfo index,
        SqlScriptOptions options)
    {
        if (!options.IncludeNonDefaultIndexOptions)
        {
            return;
        }

        var items = index.Options.DescribeNonDefaults();

        if (items.Count == 0)
        {
            return;
        }

        builder.Append(" WITH (").Append(string.Join(", ", items)).Append(')');
    }

    /// <remarks>
    /// 型別建好之後不能再改，所以全部寫在括號裡：<c>ALTER TABLE</c> 與 <c>CREATE INDEX</c>
    /// 對型別都不合法。括號裡不收 <c>CONSTRAINT 名稱</c>（資料行的 <c>DEFAULT</c> 也一樣），
    /// 查到的那些名字本來就是引擎自己配的；索引選項只收 <c>IGNORE_DUP_KEY</c>，
    /// 其餘的在型別上也設不了。
    /// </remarks>
    private static void AppendTableType(List<Statement> statements, SqlObjectStructure structure, SqlScriptContext context)
    {
        var inline = context.WithOptions(context.Options with
        {
            ConstraintNaming = SqlConstraintNaming.Never,
            IncludeFilegroup = false,
            IncludeNonDefaultIndexOptions = true
        });
        var options = inline.Options;
        var name = QualifiedName(structure.Object, options);
        var trailing = new List<string>();

        foreach (var index in structure.Indexes)
        {
            if (index.IsPrimaryKey || (index.IsUniqueConstraint && options.IncludeIndexes))
            {
                trailing.Add(KeyConstraintBody(index, options));
            }
            else if (options.IncludeIndexes && index.Form == SqlIndexForm.Rowstore)
            {
                var body = new StringBuilder();
                body.Append("INDEX ").Append(Identifier(index.Name, options)).Append(' ')
                    .Append(index.IsUnique ? "UNIQUE " : "").Append(index.TypeDescription);
                AppendIndexColumns(body, index, options);
                AppendIndexOptions(body, index, options);
                trailing.Add(body.ToString());
            }
            else if (options.IncludeIndexes)
            {
                AppendUnsupportedIndex(statements, index, inline);
            }
        }

        if (options.IncludeCheckConstraints)
        {
            foreach (var check in structure.CheckConstraints)
            {
                trailing.Add("CHECK " + check.Definition);
            }
        }

        AppendUnscriptedTraits(statements, structure, name, inline);

        var builder = new StringBuilder(EstimateCapacity(structure));
        builder.Append("CREATE TYPE ").Append(name).Append(" AS TABLE");
        AppendOpenBrace(builder, inline);
        AppendColumns(builder, structure, inline, trailing);
        builder.Append(')');
        statements.Add(new Statement(Terminate(builder, options).ToString(), batched: true));
    }

    private static void AppendUnsupportedIndex(List<Statement> statements, SqlIndexInfo index, SqlScriptContext context)
    {
        var builder = new StringBuilder();
        SqlScriptComment.AppendLine(
            builder,
            ScriptText.IndexUnsupported(Identifier(index.Name, context.Options), index.TypeDescription),
            context.NewLine);
        statements.Add(new Statement(builder.ToString(), batched: false));
    }

    private static void AppendOpenBrace(StringBuilder builder, SqlScriptContext context)
    {
        if (context.Options.BracePlacement == SqlBracePlacement.NewLine)
        {
            builder.Append(context.NewLine);
        }

        builder.Append('(').Append(context.NewLine);
    }

    /// <summary>要寫在 <c>CREATE TABLE</c> 括號裡的條件約束。</summary>
    private static List<string> BuildInlineConstraints(SqlObjectStructure structure, SqlScriptContext context)
    {
        var options = context.Options;
        var constraints = new List<string>();

        if (PeriodClause(structure, options) is { } period)
        {
            constraints.Add(period);
        }

        if (options.PrimaryKeyPlacement == SqlConstraintPlacement.Inline &&
            structure.PrimaryKey is { } primaryKey)
        {
            constraints.Add(KeyConstraintBody(primaryKey, options));
        }

        if (options.IncludeIndexes && options.UniqueConstraintPlacement == SqlConstraintPlacement.Inline)
        {
            foreach (var index in structure.Indexes)
            {
                if (index.IsUniqueConstraint)
                {
                    constraints.Add(KeyConstraintBody(index, options));
                }
            }
        }

        return constraints;
    }

    /// <summary><c>PERIOD FOR SYSTEM_TIME</c>；不是兩端都找得到時為 null。</summary>
    private static string? PeriodClause(SqlObjectStructure structure, SqlScriptOptions options)
    {
        string? start = null;
        string? end = null;

        foreach (var column in structure.Columns)
        {
            switch (column.Script.Period)
            {
                case SqlPeriodColumn.RowStart:
                    start = column.Name;
                    break;
                case SqlPeriodColumn.RowEnd:
                    end = column.Name;
                    break;
            }
        }

        return start is null || end is null
            ? null
            : "PERIOD FOR SYSTEM_TIME (" + Identifier(start, options) + ", " + Identifier(end, options) + ")";
    }

    private static SqlColumnProtection? FindProtection(SqlObjectStructure structure, SqlColumnInfo column)
    {
        foreach (var protection in structure.ColumnProtections)
        {
            if (string.Equals(protection.ColumnName, column.Name, StringComparison.Ordinal))
            {
                return protection;
            }
        }

        return null;
    }

    /// <summary>主索引鍵與唯一條件約束的本文；寫在 <c>CREATE TABLE</c> 括號裡或接在 <c>ALTER TABLE … ADD</c> 之後都是這一段。</summary>
    private static string KeyConstraintBody(SqlIndexInfo index, SqlScriptOptions options)
    {
        var builder = new StringBuilder();
        AppendConstraintName(builder, index.Name, index.IsSystemNamed, NamingOptions(index.Options.IsDisabled, options));
        builder.Append(index.IsPrimaryKey ? "PRIMARY KEY " : "UNIQUE ")
            .Append(index.TypeDescription)
            .Append(" (").Append(KeyColumns(index, options)).Append(')');
        AppendIndexOptions(builder, index, options);
        AppendDataSpace(builder, index.DataSpace, options);
        return builder.ToString();
    }

    /// <remarks>
    /// 最後一個資料行後面要不要逗號，看的是它後面還有沒有條件約束那幾行。
    ///
    /// 縮排在這裡一次套到括號裡的每一行，<paramref name="trailing"/> 進來時是
    /// 頂格的。由組字串的那幾處各自補的症狀是新增一種括號內內容時漏掉一處，
    /// 而那一行會單獨頂格——看起來像跑出了括號。
    /// </remarks>
    private static void AppendColumns(
        StringBuilder builder,
        SqlObjectStructure structure,
        SqlScriptContext context,
        IReadOnlyList<string> trailing)
    {
        var columns = structure.Columns;

        for (var index = 0; index < columns.Count; index++)
        {
            builder.Append(context.Options.Indent);
            AppendColumn(builder, columns[index], FindProtection(structure, columns[index]), context);

            if (index < columns.Count - 1 || trailing.Count > 0)
            {
                builder.Append(',');
            }

            builder.Append(context.NewLine);
        }

        for (var index = 0; index < trailing.Count; index++)
        {
            builder.Append(context.Options.Indent).Append(trailing[index]);

            if (index < trailing.Count - 1)
            {
                builder.Append(',');
            }

            builder.Append(context.NewLine);
        }
    }

    // 後續的 NOCHECK 與 DISABLE 必須指到同一個約束；可執行性優先於省略系統名稱的風格。
    private static SqlScriptOptions NamingOptions(bool isDisabled, SqlScriptOptions options) =>
        isDisabled && options.ConstraintNaming != SqlConstraintNaming.Always
            ? options with { ConstraintNaming = SqlConstraintNaming.Always } : options;

    private static string BuildConstraint(SqlIndexInfo index, string tableName, SqlScriptContext context)
    {
        var options = context.Options;
        var builder = new StringBuilder();
        builder.Append("ALTER TABLE ").Append(tableName).Append(" ADD ").Append(KeyConstraintBody(index, options));
        var naming = NamingOptions(index.Options.IsDisabled, options);
        return Complete(builder, ConstraintMissing(index.Name, index.IsSystemNamed, tableName, naming), context);
    }

    /// <summary>
    /// 條件約束不存在的條件。
    /// </summary>
    /// <remarks>
    /// 條件約束的名稱在結構描述裡唯一，所以問得了 <c>OBJECT_ID</c>；但選項省略了
    /// 名稱時（系統配的那些）就沒有東西可以問，那時回 null 讓呼叫端整個不包。
    /// </remarks>
    private static string? ConstraintMissing(string? name, bool systemNamed, string tableName, SqlScriptOptions options)
    {
        if (!RetainsConstraintName(name, systemNamed, options))
        {
            return null;
        }

        // 不拆已跳脫的名稱：[dbo].[Loan.Detail] 裡的最後一個點不是結構描述分隔符。
        return "NOT EXISTS (SELECT 1 FROM sys.objects WHERE parent_object_id = OBJECT_ID(" +
               SqlValueLiteral.Text(tableName) + ") AND name = " + SqlValueLiteral.Text(name!) + ")";
    }

    private static string BuildCreateIndex(SqlIndexInfo index, string tableName, SqlScriptContext context)
    {
        var options = context.Options;
        var builder = new StringBuilder();
        builder.Append("CREATE ");

        if (index.IsUnique)
        {
            builder.Append("UNIQUE ");
        }

        builder.Append(index.TypeDescription).Append(" INDEX ").Append(Identifier(index.Name, options))
            .Append(" ON ").Append(tableName);
        AppendIndexColumns(builder, index, options);

        if (!string.IsNullOrWhiteSpace(index.FilterDefinition))
        {
            builder.Append(" WHERE ").Append(index.FilterDefinition);
        }

        AppendIndexOptions(builder, index, options);
        AppendDataSpace(builder, index.DataSpace, options);
        return Complete(builder, IndexMissing(index.Name, tableName), context);
    }

    /// <summary>索引鍵與 <c>INCLUDE</c>，連同前面的空格。</summary>
    private static void AppendIndexColumns(StringBuilder builder, SqlIndexInfo index, SqlScriptOptions options)
    {
        if (index.Form == SqlIndexForm.Rowstore)
        {
            builder.Append(" (").Append(KeyColumns(index, options)).Append(')');
        }

        // 資料行存放區的資料行在目錄檢視上全部標成 INCLUDE；非叢集的直接列成清單，叢集的涵蓋整張表。
        var included = index.Form == SqlIndexForm.ClusteredColumnstore ? "" : IncludedColumns(index, options);

        if (included.Length > 0)
        {
            builder.Append(index.Form == SqlIndexForm.Rowstore ? " INCLUDE (" : " (").Append(included).Append(')');
        }
    }

    /// <summary>把索引停回去。</summary>
    /// <remarks>
    /// <c>CREATE INDEX</c> 的 <c>WITH</c> 括號裡沒有「停用」這個選項，只能建完再停。
    /// 不停的話那張表會多出一個來源上不存在的索引——寫入會慢下來，
    /// 而查詢計畫也會跟著改變。
    /// </remarks>
    private static string BuildDisableIndex(SqlIndexInfo index, string tableName, SqlScriptContext context)
    {
        var builder = new StringBuilder();
        builder.Append("ALTER INDEX ").Append(Identifier(index.Name, context.Options))
            .Append(" ON ").Append(tableName).Append(" DISABLE");
        return Terminate(builder, context.Options).ToString();
    }

    private static string ForeignKeyBody(SqlForeignKeyInfo foreignKey, SqlScriptOptions options)
    {
        var builder = new StringBuilder();
        builder.Append("FOREIGN KEY (").Append(ForeignKeyColumns(foreignKey, options, referenced: false))
            .Append(") REFERENCES ").Append(ReferencedName(foreignKey, options))
            .Append(" (").Append(ForeignKeyColumns(foreignKey, options, referenced: true)).Append(')');

        if (foreignKey.HasDeleteAction)
        {
            builder.Append(" ON DELETE ").Append(foreignKey.DeleteAction.Replace('_', ' '));
        }

        if (foreignKey.HasUpdateAction)
        {
            builder.Append(" ON UPDATE ").Append(foreignKey.UpdateAction.Replace('_', ' '));
        }

        if (foreignKey.IsNotForReplication)
        {
            builder.Append(" NOT FOR REPLICATION");
        }

        return builder.ToString();
    }

    private static string KeyColumns(SqlIndexInfo index, SqlScriptOptions options)
    {
        var builder = new StringBuilder();

        foreach (var column in index.Columns)
        {
            if (column.IsIncluded)
            {
                continue;
            }

            Separate(builder);
            builder.Append(Identifier(column.Name, options));

            if (column.IsDescending)
            {
                builder.Append(" DESC");
            }
            else if (!options.OmitAscendingKeyword)
            {
                builder.Append(" ASC");
            }
        }

        return builder.ToString();
    }

    private static string IncludedColumns(SqlIndexInfo index, SqlScriptOptions options)
    {
        var builder = new StringBuilder();

        foreach (var column in index.Columns)
        {
            if (!column.IsIncluded)
            {
                continue;
            }

            Separate(builder);
            builder.Append(Identifier(column.Name, options));
        }

        return builder.ToString();
    }

    private static string ForeignKeyColumns(
        SqlForeignKeyInfo foreignKey,
        SqlScriptOptions options,
        bool referenced)
    {
        var builder = new StringBuilder();

        foreach (var column in foreignKey.Columns)
        {
            Separate(builder);
            builder.Append(Identifier(referenced ? column.ReferencedName : column.Name, options));
        }

        return builder.ToString();
    }

    private static void Separate(StringBuilder builder)
    {
        if (builder.Length > 0)
        {
            builder.Append(", ");
        }
    }

    private static string ReferencedName(SqlForeignKeyInfo foreignKey, SqlScriptOptions options) =>
        Identifier(foreignKey.ReferencedSchemaName, options) + "." +
        Identifier(foreignKey.ReferencedObjectName, options);

    private static string QualifiedName(SqlObjectInfo info, SqlScriptOptions options) =>
        options.QuoteIdentifiers
            ? info.QualifiedName
            : Identifier(info.SchemaName, options) + "." + Identifier(info.Name, options);

    private static StringBuilder Terminate(StringBuilder builder, SqlScriptOptions options) =>
        builder.Append(options.StatementTerminator);

    /// <remarks>
    /// 批次分隔字元關掉時敘述之間隔一個空行。全部接在一起的話，
    /// <c>CREATE TABLE</c> 後面緊接著 <c>ALTER TABLE</c> 是一整片看不出段落的文字。
    ///
    /// 敘述本身已經以換行結尾時不再補一個：模組的定義原文來自資料庫，
    /// 而它結不結尾帶換行完全看當初是誰建的，補下去就多出一行空白。
    /// </remarks>
    private static string Join(IReadOnlyList<Statement> statements, SqlScriptContext context)
    {
        var separated = context.Options.BatchSeparation == SqlBatchSeparation.BetweenStatements;
        var builder = new StringBuilder();
        var batchHasStatement = false;

        foreach (var statement in statements)
        {
            // 模組必須位於新批次開頭；只在它後面加 GO 無法隔開前面的 CREATE TABLE／SET。
            if (statement.RequiresBatch && batchHasStatement)
            {
                builder.Append(context.Options.BatchSeparator).Append(context.NewLine);
            }
            builder.Append(statement.Text);

            if (!statement.Text.EndsWith(context.NewLine, StringComparison.Ordinal))
            {
                builder.Append(context.NewLine);
            }

            if ((separated && statement.Batched) || statement.RequiresBatch)
            {
                builder.Append(context.Options.BatchSeparator).Append(context.NewLine);
                batchHasStatement = false;
            }
            else
            {
                builder.Append(context.NewLine);
                batchHasStatement |= statement.Batched;
            }
        }

        return builder.ToString();
    }

    private static int EstimateCapacity(SqlObjectStructure structure) =>
        64 + (structure.Columns.Count * 96);
}
