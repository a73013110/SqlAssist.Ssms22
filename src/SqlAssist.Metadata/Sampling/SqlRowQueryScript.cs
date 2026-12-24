using System;
using System.Text;
using SqlAssist.Core.Parsing;
using SqlAssist.Core.Sampling;
using SqlAssist.Metadata.Model;

namespace SqlAssist.Metadata.Sampling;

/// <summary>
/// 「在查詢視窗開啟」給的那一句：同一個物件、同一個條件，讓使用者接著改。
/// </summary>
/// <remarks>
/// 與預覽自己執行的不是同一份：預覽的那一份為了不拖累伺服器加了抽頁、截斷與轉型，
/// 拿給人接著寫只會全部刪掉重來。
/// </remarks>
public static class SqlRowQueryScript
{
    /// <param name="database">名稱前面要寫的資料庫；查詢視窗就在那個資料庫上時傳 null。</param>
    public static string Build(SqlObjectInfo target, string? database, SqlRowCondition condition, string newLine)
    {
        if (target is null) throw new ArgumentNullException(nameof(target));
        if (condition is null) throw new ArgumentNullException(nameof(condition));

        var builder = new StringBuilder("SELECT TOP (").Append(SqlRowSamplePlan.RowLimit).Append(") *").Append(newLine).Append("FROM ");

        if (!string.IsNullOrEmpty(database)) builder.Append(SqlIdentifier.Quote(database!)).Append('.');

        builder.Append(target.QualifiedName);
        if (!condition.IsEmpty) builder.Append(newLine).Append("WHERE ").Append(condition.Text);

        // 條件可能以 -- 註解結尾，分號接在同一行會被吃掉。
        return builder.Append(newLine).Append(';').Append(newLine).ToString();
    }
}
