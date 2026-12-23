using System;
using System.ComponentModel;

namespace SqlAssist.Metadata.Model;

/// <summary>預存程序或函式的單一參數。</summary>
public sealed class SqlParameterInfo
{
    [Localizable(false)]
    public SqlParameterInfo(int ordinal, string name, string dataType, bool isOutput)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentException("參數名稱不可為空。", nameof(name));
        }

        Ordinal = ordinal;
        Name = name;
        DataType = dataType ?? string.Empty;
        IsOutput = isOutput;
    }

    public int Ordinal { get; }

    /// <summary>純量函式的傳回值（<c>parameter_id</c> 是 0），不是呼叫時傳得進去的東西。</summary>
    public bool IsReturnValue => Ordinal <= 0;

    /// <summary>含 <c>@</c> 前綴的參數名稱；傳回值沒有名稱，這裡是給人看的說明字。</summary>
    public string Name { get; }

    public string DataType { get; }

    public bool IsOutput { get; }

    public string ToScriptLine()
    {
        return IsOutput
            ? $"{Name} {DataType} OUTPUT"
            : $"{Name} {DataType}";
    }

    public override string ToString() => ToScriptLine();
}
