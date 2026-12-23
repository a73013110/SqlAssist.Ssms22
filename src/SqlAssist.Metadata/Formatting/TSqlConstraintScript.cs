using System.Text;
using SqlAssist.Core.Scripting;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.ResultGrid;
using static SqlAssist.Metadata.Formatting.TSqlColumnScript;
using static SqlAssist.Metadata.Formatting.TSqlIndexScript;
using static SqlAssist.Metadata.Formatting.TSqlStatementScript;

namespace SqlAssist.Metadata.Formatting;

/// <summary>
/// <see cref="TSqlScriptRenderer"/> 裡屬於一個條件約束的那一段：<c>ALTER TABLE … ADD</c>、停用，
/// 以及停用時名稱非寫不可的規則。
/// </summary>
internal static class TSqlConstraintScript
{
    public static string BuildConstraint(SqlIndexInfo index, string tableName, SqlScriptContext context)
    {
        var options = context.Options;
        var builder = new StringBuilder();
        builder.Append("ALTER TABLE ").Append(tableName).Append(" ADD ").Append(KeyConstraintBody(index, options));
        var naming = NamingOptions(index.Options.IsDisabled, options);
        return Complete(builder, ConstraintMissing(index.Name, index.IsSystemNamed, tableName, naming), context);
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
    public static string BuildDefaultConstraint(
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

    /// <summary>一個 <c>CHECK</c> 或外來鍵條件約束。</summary>
    /// <remarks>
    /// 停用的條件約束連建立時都要 <c>WITH NOCHECK</c>：<c>ALTER TABLE</c> 預設
    /// 會拿現有的資料驗一次，而那些資料正是當初讓它被停用的原因。
    /// </remarks>
    /// <param name="body">條件約束名稱之後的那一段。</param>
    /// <param name="withNoCheck">啟用中的也不驗既有資料。</param>
    public static string BuildRuleConstraint(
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
        return Complete(builder, ConstraintMissing(constraint.Name, constraint.IsSystemNamed, tableName, options), context);
    }

    /// <summary>把條件約束停回去。</summary>
    public static string BuildDisableConstraint(SqlRuleConstraint constraint, string tableName, SqlScriptOptions options)
    {
        var builder = new StringBuilder();
        builder.Append("ALTER TABLE ").Append(tableName)
            .Append(" NOCHECK CONSTRAINT ").Append(Identifier(constraint.Name, options));
        return Terminate(builder, options).ToString();
    }

    // 後續的 NOCHECK 與 DISABLE 必須指到同一個約束；可執行性優先於省略系統名稱的風格。
    public static SqlScriptOptions NamingOptions(bool isDisabled, SqlScriptOptions options) =>
        isDisabled && options.ConstraintNaming != SqlConstraintNaming.Always
            ? options with { ConstraintNaming = SqlConstraintNaming.Always } : options;

    public static string ForeignKeyBody(SqlForeignKeyInfo foreignKey, SqlScriptOptions options)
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

    private static string ReferencedName(SqlForeignKeyInfo foreignKey, SqlScriptOptions options) =>
        Identifier(foreignKey.ReferencedSchemaName, options) + "." +
        Identifier(foreignKey.ReferencedObjectName, options);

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
}
