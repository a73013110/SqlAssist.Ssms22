using System;
using System.Globalization;
using System.Text;
using System.Xml;

namespace SqlAssist.Core.Tabular;

/// <summary>一格的值與外觀；寫出時才知道自己的位址。</summary>
internal sealed class XlsxCell
{
    private readonly long? _number;

    private XlsxCell(string text, long? number, XlsxStyle style, string? location)
    {
        Text = text;
        _number = number;
        Style = style;
        Location = location;
    }

    public string Text { get; }

    public XlsxStyle Style { get; }

    /// <summary>頁內連結的目的地（<c>'頁名'!A1</c>）；不是連結時為 null。</summary>
    public string? Location { get; }

    public static XlsxCell ForText(string text, XlsxStyle style) => new(text, null, style, null);

    public static XlsxCell ForNumber(long value, XlsxStyle style) => new("", value, style, null);

    public static XlsxCell ForLink(string text, string location, XlsxStyle style) => new(text, null, style, location);

    /// <summary>畫面上看到的字：數字照千分位寫。</summary>
    public string DisplayText => _number is { } number ? number.ToString("#,##0", CultureInfo.InvariantCulture) : Text;

    public void Write(XmlWriter writer, string reference)
    {
        const string main = XlsxWorkbook.MainNamespace;
        writer.WriteStartElement("c", main);
        writer.WriteAttributeString("r", reference);
        writer.WriteAttributeString("s", ((int)Style + 1).ToString(CultureInfo.InvariantCulture));

        if (_number is { } number)
        {
            writer.WriteElementString("v", main, number.ToString(CultureInfo.InvariantCulture));
        }
        else if (Text.Length > 0)
        {
            writer.WriteAttributeString("t", "inlineStr");
            writer.WriteStartElement("is", main);
            writer.WriteStartElement("t", main);
            writer.WriteAttributeString("xml", "space", null, "preserve");
            writer.WriteString(Clean(Text));
            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    /// <summary>
    /// 最長那一行佔幾個字元寬：全形字（中日韓、全形標點）與補充平面的字算 2，其他算 1。
    /// </summary>
    /// <remarks>
    /// 欄寬的單位是預設字型的數字寬；比例字型的拉丁字母多半比數字窄，全形字約是它的兩倍。
    /// 只拿來估欄寬與列高，寧寬勿窄。
    /// </remarks>
    public static double DisplayWidth(string text)
    {
        double widest = 0, current = 0;
        foreach (var c in text)
        {
            if (c == '\n')
            {
                widest = Math.Max(widest, current);
                current = 0;
                continue;
            }

            if (char.IsLowSurrogate(c)) continue;
            current += char.IsHighSurrogate(c) || IsWide(c) ? 2 : 1;
        }

        return Math.Max(widest, current);
    }

    /// <summary>在 <paramref name="width"/> 字元寬的欄裡，<paramref name="text"/> 折成幾行。</summary>
    public static int LineCount(string text, double width)
    {
        var usable = Math.Max(1, width);
        var lines = 0;
        foreach (var line in text.Split('\n'))
        {
            lines += Math.Max(1, (int)Math.Ceiling(DisplayWidth(line) / usable));
        }

        return lines;
    }

    private static bool IsWide(char c) =>
        (c >= 0x1100 && c <= 0x115F) || (c >= 0x2E80 && c <= 0xA4CF) || (c >= 0xAC00 && c <= 0xD7A3) ||
        (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFE30 && c <= 0xFE4F) || (c >= 0xFF00 && c <= 0xFF60) || (c >= 0xFFE0 && c <= 0xFFE6);

    /// <summary>A1 樣式的位址；列、欄都從 1 數。</summary>
    public static string Reference(int row, int column) => ColumnName(column) + row.ToString(CultureInfo.InvariantCulture);

    /// <summary>絕對位址的範圍（<c>$A$4:$J$20</c>），給隱藏名稱用。</summary>
    public static string Absolute((int FirstRow, int FirstColumn, int LastRow, int LastColumn) range) =>
        "$" + ColumnName(range.FirstColumn) + "$" + range.FirstRow.ToString(CultureInfo.InvariantCulture) + ":$" +
        ColumnName(range.LastColumn) + "$" + range.LastRow.ToString(CultureInfo.InvariantCulture);

    public static string ColumnName(int column)
    {
        var name = new StringBuilder();
        for (var value = column; value > 0; value = (value - 1) / 26)
        {
            name.Insert(0, (char)('A' + (value - 1) % 26));
        }

        return name.ToString();
    }

    /// <summary>
    /// 拿掉 XML 1.0 不收的控制字元、把落單的代理字元換成 U+FFFD；儲存格上限 32767 個字元，超過的截掉。
    /// </summary>
    /// <remarks>
    /// 說明是使用者寫的任意文字：混進一個 <c>\u0001</c> 整份檔案 Excel 就說毀損；被 <c>LEFT</c> 切斷的
    /// 表情符號只剩半個，寫出器會直接擲例外、整份匯出失敗。截斷也不落在一對的中間。
    /// </remarks>
    public static string Clean(string text)
    {
        const int maxLength = 32767;
        StringBuilder? clean = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                clean?.Append(c).Append(text[i + 1]);
                i++;
                continue;
            }

            if (c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD))
            {
                clean?.Append(c);
                continue;
            }

            clean ??= new StringBuilder(text, 0, i, text.Length);
            if (char.IsSurrogate(c)) clean.Append('\uFFFD');
        }

        var result = clean?.ToString() ?? text;
        if (result.Length <= maxLength) return result;
        return result.Substring(0, char.IsHighSurrogate(result[maxLength - 1]) ? maxLength - 1 : maxLength);
    }
}
