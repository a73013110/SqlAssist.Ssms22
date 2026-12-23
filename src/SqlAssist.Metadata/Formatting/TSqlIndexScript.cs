using System.Text;
using SqlAssist.Core.Scripting;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.ResultGrid;
using static SqlAssist.Metadata.Formatting.TSqlColumnScript;
using static SqlAssist.Metadata.Formatting.TSqlConstraintScript;
using static SqlAssist.Metadata.Formatting.TSqlStatementScript;

namespace SqlAssist.Metadata.Formatting;

/// <summary>
/// <see cref="TSqlScriptRenderer"/> 裡屬於一個索引的那一段：建立、停用，以及主索引鍵與唯一條件約束的本文。
/// </summary>
internal static class TSqlIndexScript
{
    public static string BuildCreateIndex(SqlIndexInfo index, string tableName, SqlScriptContext context)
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

    /// <summary>寫在 <c>CREATE TYPE … AS TABLE</c> 括號裡的索引；型別建好之後不能再加。</summary>
    public static string InlineIndex(SqlIndexInfo index, SqlScriptOptions options)
    {
        var builder = new StringBuilder();
        builder.Append("INDEX ").Append(Identifier(index.Name, options)).Append(' ')
            .Append(index.IsUnique ? "UNIQUE " : "").Append(index.TypeDescription);
        AppendIndexColumns(builder, index, options);
        AppendIndexOptions(builder, index, options);
        return builder.ToString();
    }

    /// <summary>把索引停回去。</summary>
    /// <remarks>
    /// <c>CREATE INDEX</c> 的 <c>WITH</c> 括號裡沒有「停用」這個選項，只能建完再停。
    /// 不停的話那張表會多出一個來源上不存在的索引——寫入會慢下來，
    /// 而查詢計畫也會跟著改變。
    /// </remarks>
    public static string BuildDisableIndex(SqlIndexInfo index, string tableName, SqlScriptContext context)
    {
        var builder = new StringBuilder();
        builder.Append("ALTER INDEX ").Append(Identifier(index.Name, context.Options))
            .Append(" ON ").Append(tableName).Append(" DISABLE");
        return Terminate(builder, context.Options).ToString();
    }

    /// <summary>主索引鍵與唯一條件約束的本文；寫在 <c>CREATE TABLE</c> 括號裡或接在 <c>ALTER TABLE … ADD</c> 之後都是這一段。</summary>
    public static string KeyConstraintBody(SqlIndexInfo index, SqlScriptOptions options)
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
    /// 索引名稱只在它所屬的資料表裡唯一，不在結構描述裡，所以問不了
    /// <c>OBJECT_ID</c>——那個函式對索引一律回傳 NULL，包出來的 <c>IF</c>
    /// 會永遠成立，於是第二次執行照樣失敗。
    /// </remarks>
    private static string IndexMissing(string indexName, string tableName) =>
        "NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(" +
        SqlValueLiteral.Text(tableName) + ") AND name = " +
        SqlValueLiteral.Text(indexName) + ")";
}
