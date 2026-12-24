using System;
using System.Text;
using SqlAssist.Core.Parsing;
using SqlAssist.Core.Scripting;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.ResultGrid;

namespace SqlAssist.Metadata.Formatting;

/// <summary>
/// <see cref="TSqlScriptRenderer"/> 裡屬於一個資料行的那一段：型別、保護、可否為 NULL、
/// 識別值與預設值，加上名稱要不要寫出來的規則。
/// </summary>
internal static class TSqlColumnScript
{
    /// <summary>
    /// 一個資料行的定義。
    /// </summary>
    /// <remarks>
    /// 子句順序照 SQL Server 接受的寫法排：型別、定序、保護、SPARSE、ROWGUIDCOL、期間，
    /// 然後是可否為 NULL 與 IDENTITY（兩者的先後由選項決定，Fidelity 寫
    /// <c>NOT NULL IDENTITY(1, 1)</c>，SSMS 寫 <c>IDENTITY(1,1) NOT NULL</c>），
    /// 最後才是預設值。
    ///
    /// 計算資料行不寫型別：寫了整段指令碼貼上去就會失敗。
    /// </remarks>
    /// <param name="protection">遮罩或加密；沒有或問不到時為 null，問不到的由呼叫端另外寫明。</param>
    public static void AppendColumn(
        StringBuilder builder,
        SqlColumnInfo column,
        SqlColumnProtection? protection,
        SqlScriptContext context)
    {
        var options = context.Options;
        builder.Append(Identifier(column.Name, options)).Append(' ');

        if (column.IsComputed)
        {
            AppendComputedColumn(builder, column, options);
            return;
        }

        builder.Append(DataType(column, options));
        AppendCollation(builder, column, protection, context);
        AppendProtection(builder, protection, options);

        if (options.IncludeSparse && column.Script.IsSparse)
        {
            builder.Append(" SPARSE");
        }

        if (options.IncludeSparse && column.Script.IsColumnSet)
        {
            builder.Append(" COLUMN_SET FOR ALL_SPARSE_COLUMNS");
        }

        if (options.IncludeRowGuidCol && column.Script.IsRowGuidCol)
        {
            builder.Append(" ROWGUIDCOL");
        }

        if (column.Script.Period != SqlPeriodColumn.None)
        {
            builder.Append(" GENERATED ALWAYS AS ROW ")
                .Append(column.Script.Period == SqlPeriodColumn.RowStart ? "START" : "END")
                .Append(column.Script.IsHidden ? " HIDDEN" : "");
        }

        if (options.NullabilityOrder == SqlNullabilityOrder.AfterIdentity)
        {
            AppendIdentity(builder, column, options);
            builder.Append(column.IsNullable ? " NULL" : " NOT NULL");
        }
        else
        {
            builder.Append(column.IsNullable ? " NULL" : " NOT NULL");
            AppendIdentity(builder, column, options);
        }

        AppendDefault(builder, column, options);
    }

    /// <remarks>
    /// 可否為 NULL 只有在 <c>PERSISTED</c> 後面才寫得出來：沒有存下來的計算資料行
    /// 根本不接受那個宣告，硬寫是一段跑不動的指令碼。
    /// </remarks>
    private static void AppendComputedColumn(
        StringBuilder builder,
        SqlColumnInfo column,
        SqlScriptOptions options)
    {
        // 運算式取不到的話走不到這裡：TryBuildUnavailableScript 已經整段換成註解。
        builder.Append("AS ").Append(column.ComputedDefinition);

        if (!options.IncludePersisted || !column.Script.IsPersisted)
        {
            return;
        }

        builder.Append(" PERSISTED");

        if (!column.IsNullable)
        {
            builder.Append(" NOT NULL");
        }
    }

    private static void AppendIdentity(StringBuilder builder, SqlColumnInfo column, SqlScriptOptions options)
    {
        if (!column.IsIdentity)
        {
            return;
        }

        builder.Append(" IDENTITY");

        var seed = column.Script.IdentitySeed;
        var increment = column.Script.IdentityIncrement;

        // 種子查不到時只寫關鍵字。猜一組 (1, 1) 出來是指令碼在說謊：
        // 那張表可能是從別處匯入的，種子根本不是 1。
        if (options.IncludeIdentitySeed && !string.IsNullOrEmpty(seed) && !string.IsNullOrEmpty(increment))
        {
            builder.Append('(').Append(seed)
                .Append(options.SpaceAfterArgumentComma ? ", " : ",")
                .Append(increment).Append(')');
        }

        if (column.Script.IsIdentityNotForReplication)
        {
            builder.Append(" NOT FOR REPLICATION");
        }
    }

    /// <summary>動態資料遮罩與 Always Encrypted。</summary>
    /// <remarks>
    /// 不由選項決定：少了這一段照樣建得起來，建出來的卻是一張把個資攤開來的資料表。
    /// </remarks>
    private static void AppendProtection(
        StringBuilder builder,
        SqlColumnProtection? protection,
        SqlScriptOptions options)
    {
        if (protection?.MaskingFunction is { Length: > 0 } function)
        {
            builder.Append(" MASKED WITH (FUNCTION = ").Append(SqlValueLiteral.Text(function, unicode: false)).Append(')');
        }

        if (protection?.EncryptionKeyName is { } key)
        {
            builder.Append(" ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = ").Append(Identifier(key, options))
                .Append(", ENCRYPTION_TYPE = ").Append(protection.EncryptionType)
                .Append(", ALGORITHM = '").Append(protection.EncryptionAlgorithm).Append("')");
        }
    }

    /// <remarks>
    /// 資料庫定序查不到時<b>一定要</b>寫出資料行定序。省略等於讓目的地用自己的
    /// 資料庫定序，而排序、比較與唯一索引的行為會跟著換，畫面上卻看不出差別。
    /// </remarks>
    private static void AppendCollation(
        StringBuilder builder,
        SqlColumnInfo column,
        SqlColumnProtection? protection,
        SqlScriptContext context)
    {
        var collation = column.Script.CollationName;

        if (string.IsNullOrEmpty(collation) || column.Script.TypeSchemaName is not null)
        {
            return;
        }

        // 加密的字元資料行只收 BIN2 定序，省略就是一句執行不了的定義；可執行性優先於風格。
        var required = protection?.EncryptionKeyName is not null;

        if (!required && context.Options.Collation == SqlCollationOutput.Never)
        {
            return;
        }

        if (!required &&
            context.Options.Collation == SqlCollationOutput.WhenDifferentFromDatabase &&
            context.DatabaseCollation is { Length: > 0 } databaseCollation &&
            string.Equals(collation, databaseCollation, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        builder.Append(" COLLATE ").Append(collation);
    }

    private static void AppendDefault(StringBuilder builder, SqlColumnInfo column, SqlScriptOptions options)
    {
        if (string.IsNullOrEmpty(column.DefaultDefinition))
        {
            return;
        }

        builder.Append(' ');
        AppendConstraintName(
            builder,
            column.Script.DefaultConstraintName,
            column.Script.DefaultIsSystemNamed,
            options);
        builder.Append("DEFAULT ").Append(column.DefaultDefinition);
    }

    /// <summary>寫出 <c>CONSTRAINT [名稱] </c>（含結尾空白），或什麼都不寫。</summary>
    public static void AppendConstraintName(
        StringBuilder builder,
        string? name,
        bool systemNamed,
        SqlScriptOptions options)
    {
        if (!RetainsConstraintName(name, systemNamed, options))
        {
            return;
        }

        builder.Append("CONSTRAINT ").Append(Identifier(name!, options)).Append(' ');
    }

    public static bool RetainsConstraintName(string? name, bool systemNamed, SqlScriptOptions options) =>
        !string.IsNullOrEmpty(name) && options.ConstraintNaming != SqlConstraintNaming.Never &&
        (options.ConstraintNaming != SqlConstraintNaming.OnlyUserNamed || !systemNamed);

    private static string DataType(SqlColumnInfo column, SqlScriptOptions options)
    {
        var script = column.Script;

        if (script.TypeSchemaName is { } schema)
        {
            return TypeName(schema, options) + "." + TypeName(script.TypeName, options);
        }

        if (script.XmlCollectionName is { } collection)
        {
            return TypeName(script.TypeName, options) + (options.SpaceBeforeTypeArguments ? " (" : "(") +
                   (script.IsXmlDocument ? "DOCUMENT " : "") +
                   Identifier(script.XmlCollectionSchemaName ?? "", options) + "." + Identifier(collection, options) + ")";
        }

        // 型別的原始欄位查不到時（指令碼宣告的資料表）只剩已經組好的字串，
        // 那一份改寫不了排版，原樣帶出去比猜一個好。
        return script.TypeName.Length == 0
            ? column.DataType
            : SqlTypeFormatter.Format(
                script.TypeName,
                script.MaxLength,
                script.Precision,
                script.Scale,
                options.QuoteDataTypes,
                options.SpaceBeforeTypeArguments,
                options.SpaceAfterArgumentComma,
                script.VectorDimensions,
                script.VectorBaseType);
    }

    private static string TypeName(string name, SqlScriptOptions options) =>
        options.QuoteDataTypes ? SqlIdentifier.Quote(name) : SqlIdentifier.QuoteIfNeeded(name);

    /// <remarks>
    /// 關掉方括號之後仍然會替保留字與形狀不合法的名稱加括號——那不是風格，
    /// 少了它指令碼執行不了。判斷只有 <c>SqlIdentifier</c> 一份。
    /// </remarks>
    public static string Identifier(string name, SqlScriptOptions options) =>
        options.QuoteIdentifiers ? SqlIdentifier.Quote(name) : SqlIdentifier.QuoteIfNeeded(name);
}
