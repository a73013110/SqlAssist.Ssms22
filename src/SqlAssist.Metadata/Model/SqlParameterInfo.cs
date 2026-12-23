using System;
using System.ComponentModel;
using SqlAssist.Core.Statements;

namespace SqlAssist.Metadata.Model;

/// <summary>預存程序或函式的單一參數。</summary>
public sealed class SqlParameterInfo
{
    [Localizable(false)]
    public SqlParameterInfo(int ordinal, string name, string dataType, bool isOutput, bool isTableType = false)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentException("參數名稱不可為空。", nameof(name));
        }

        Ordinal = ordinal;
        Name = name;
        DataType = dataType ?? string.Empty;
        IsOutput = isOutput;
        IsTableType = isTableType;
    }

    public int Ordinal { get; }

    /// <summary>純量函式的傳回值（<c>parameter_id</c> 是 0），不是呼叫時傳得進去的東西。</summary>
    public bool IsReturnValue => Ordinal <= 0;

    /// <summary>含 <c>@</c> 前綴的參數名稱；傳回值沒有名稱，這裡是給人看的說明字。</summary>
    public string Name { get; }

    /// <summary>型別；使用者自訂的帶結構描述（<c>dbo.BarcodeType</c>）。</summary>
    public string DataType { get; }

    public bool IsOutput { get; }

    /// <summary>資料表值參數；只收變數，宣告時一定帶 <c>READONLY</c>。</summary>
    public bool IsTableType { get; }

    /// <summary>型別之後的修飾字：<c>OUTPUT</c>、<c>READONLY</c>，兩者都不是時為空字串。</summary>
    public string Direction => IsOutput ? "OUTPUT" : IsTableType ? "READONLY" : string.Empty;

    /// <summary>型別連同 <see cref="Direction"/>。</summary>
    public string TypeText => Direction.Length == 0 ? DataType : DataType + " " + Direction;

    public string ToScriptLine() => Name + " " + TypeText;

    /// <summary>展開與參數提示用的那一份。</summary>
    /// <param name="isOptional">模組定義裡寫了預設值；目錄檢視說不出來，見 <see cref="SqlStatementParameter"/>。</param>
    public SqlStatementParameter ToStatementParameter(bool isOptional) =>
        new(Name, DataType, IsOutput, isOptional, IsTableType);

    public override string ToString() => ToScriptLine();
}
