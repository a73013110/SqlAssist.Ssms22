using System;

namespace SqlAssist.Metadata.Model;

/// <summary>一個資料行上的動態資料遮罩或 Always Encrypted。</summary>
/// <remarks>
/// 屬於第四層：建議清單與停留提示用不到，而它要的兩個目錄檢視在舊版上整個不存在。
/// 少寫這一段的指令碼照樣執行得過，建出來的卻是一張把個資攤開來的資料表。
/// </remarks>
public sealed class SqlColumnProtection
{
    public SqlColumnProtection(
        string columnName,
        string? maskingFunction = null,
        string? encryptionKeyName = null,
        string? encryptionType = null,
        string? encryptionAlgorithm = null)
    {
        ColumnName = columnName ?? throw new ArgumentNullException(nameof(columnName));
        MaskingFunction = maskingFunction;
        EncryptionKeyName = encryptionKeyName;
        EncryptionType = encryptionType;
        EncryptionAlgorithm = encryptionAlgorithm;
    }

    public string ColumnName { get; }

    /// <summary><c>MASKED WITH</c> 的函式原文，例如 <c>email()</c>；沒有遮罩時為 null。</summary>
    public string? MaskingFunction { get; }

    /// <summary>資料行加密金鑰；沒有加密時為 null。</summary>
    public string? EncryptionKeyName { get; }

    /// <summary><c>DETERMINISTIC</c> 或 <c>RANDOMIZED</c>。</summary>
    public string? EncryptionType { get; }

    public string? EncryptionAlgorithm { get; }
}
