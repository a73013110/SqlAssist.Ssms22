using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SqlAssist.Core.Tabular;

/// <summary>Excel 頁名的規則：31 個字元以內、不含 <c>[]:*?/\</c>、不分大小寫不重複、不能叫 History。</summary>
public static class XlsxSheetNames
{
    public const int MaxLength = 31;

    private static readonly char[] Invalid = { '[', ']', ':', '*', '?', '/', '\\' };

    /// <summary>照規則改寫 <paramref name="name"/>，與 <paramref name="taken"/> 撞名時在尾端加 <c> (2)</c>、<c> (3)</c>。</summary>
    public static string MakeUnique(string name, ISet<string> taken)
    {
        if (taken is null) throw new ArgumentNullException(nameof(taken));

        var clean = new StringBuilder();
        foreach (var c in name ?? string.Empty)
        {
            clean.Append(Array.IndexOf(Invalid, c) >= 0 || char.IsControl(c) ? '_' : c);
        }

        var basis = clean.ToString().Trim().Trim('\'');
        if (basis.Length == 0 || string.Equals(basis, "History", StringComparison.OrdinalIgnoreCase)) basis = "Sheet";
        if (basis.Length > MaxLength) basis = basis.Substring(0, MaxLength);

        var candidate = basis;
        for (var n = 2; taken.Contains(candidate); n++)
        {
            var suffix = " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
            candidate = (basis.Length + suffix.Length > MaxLength ? basis.Substring(0, MaxLength - suffix.Length) : basis) + suffix;
        }

        return candidate;
    }

    /// <summary>公式與連結裡引用頁名的寫法：一律加單引號，名稱裡的單引號寫兩次。</summary>
    public static string Quote(string name) => "'" + (name ?? string.Empty).Replace("'", "''") + "'";
}
