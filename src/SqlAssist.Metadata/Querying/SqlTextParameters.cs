using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using SqlAssist.Metadata.ResultGrid;

namespace SqlAssist.Metadata.Querying;

/// <summary>
/// 產生本文時把每一個文字值收成參數，本文裡只留下參數名稱。
/// </summary>
/// <remarks>
/// 給「同一份產生器既要給人看、又要直接執行」的本文用：給人看的那一份寫字面值
/// （<see cref="SqlValueLiteral.Text"/>），執行的那一份換成 <see cref="Write"/>，兩份的敘述逐字相同，
/// 只有值的寫法不同。相同的值共用一個參數，一張表的幾百個資料行才不會把結構描述與名稱各送幾百次。
/// </remarks>
internal sealed class SqlTextParameters
{
    /// <summary>
    /// 一句命令收得下的參數個數；超過的整句被拒絕。
    /// </summary>
    /// <remarks>上限是 2100，驅動程式把本文與參數宣告也當成兩個參數送。</remarks>
    public const int MaximumPerCommand = 2098;

    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly List<SqlQueryParameter> _parameters = new();

    /// <summary>值寫進本文的樣子：參數名稱；null 寫成 <c>NULL</c>。</summary>
    public string Write(string? value)
    {
        if (value is null) return SqlValueLiteral.Null;

        if (!_names.TryGetValue(value, out var name))
        {
            name = "@p" + _parameters.Count.ToString(CultureInfo.InvariantCulture);
            _names.Add(value, name);
            _parameters.Add(new SqlQueryParameter(name, DbType.String, value));
        }

        return name;
    }

    public SqlQueryParameter[] ToArray() => _parameters.ToArray();
}
