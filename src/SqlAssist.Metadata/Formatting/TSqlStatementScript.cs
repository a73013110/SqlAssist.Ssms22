using System.Text;
using SqlAssist.Core.Scripting;
using SqlAssist.Metadata.Model;
using static SqlAssist.Metadata.Formatting.TSqlColumnScript;

namespace SqlAssist.Metadata.Formatting;

/// <summary><see cref="TSqlScriptRenderer"/> 各種敘述共用的收尾、名稱與儲存位置。</summary>
internal static class TSqlStatementScript
{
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
    public static string Complete(StringBuilder builder, string? missing, SqlScriptContext context)
    {
        var statement = Terminate(builder, context.Options).ToString();
        return missing is not null && context.Options.ExistenceCheck == SqlExistenceCheck.IfNotExists
            ? "IF " + missing + context.NewLine + statement
            : statement;
    }

    public static StringBuilder Terminate(StringBuilder builder, SqlScriptOptions options) =>
        builder.Append(options.StatementTerminator);

    public static string QualifiedName(SqlObjectInfo info, SqlScriptOptions options) =>
        options.QuoteIdentifiers
            ? info.QualifiedName
            : Identifier(info.SchemaName, options) + "." + Identifier(info.Name, options);

    public static void Separate(StringBuilder builder)
    {
        if (builder.Length > 0)
        {
            builder.Append(", ");
        }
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
    public static void AppendDataSpace(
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
}
