using System;
using System.Globalization;
using System.Xml;

namespace SqlAssist.Core.Tabular;

/// <summary>
/// 樣式表：字型、框線與格式各幾種；<c>cellXfs</c> 第 0 個是空白格的預設，之後照 <see cref="XlsxStyle"/> 的順序；
/// 隔列淡底是 <c>dxfs</c> 的第 0 個，由條件式格式套上。
/// </summary>
/// <remarks>
/// 字級：內文、表頭、脈絡與程式碼都是 12，標題 20——沒有 10、11，螢幕上讀描述不必放大。
/// 色票只有一組中性灰加一個連結藍；框線只剩表頭下緣那一條，列與列靠隔列的淡底分開，
/// 不畫列間線——淡底加橫線是兩種分隔疊在一起，讀起來比沒有更亂。
/// </remarks>
internal static class XlsxStyleSheet
{
    /// <summary>內文字型；Windows 都有，中文由系統的字型連結補上微軟正黑體。</summary>
    private const string BodyFont = "Segoe UI";

    /// <summary>標題與表頭；同一個字族的半粗，比 Excel 的粗體細緻。</summary>
    private const string HeadingFont = "Segoe UI Semibold";

    private const string CodeFont = "Consolas";

    /// <summary>字：近黑而不是純黑。</summary>
    private const string Ink = "FF1D1D1F";

    /// <summary>脈絡那一行的中灰。</summary>
    private const string Secondary = "FF6E6E73";

    /// <summary>序號的淡灰；列的位置，不是資料。</summary>
    private const string Tertiary = "FFAEAEB2";

    private const string LinkBlue = "FF0066CC";

    private const string CodeInk = "FF3A3A3C";

    /// <summary>隔列淡底；與表頭的深色下緣一起，是整張表僅有的兩種分隔。</summary>
    private const string BandFill = "FFF5F5F7";

    public static void Write(XmlWriter writer)
    {
        writer.WriteStartElement("styleSheet", XlsxWorkbook.MainNamespace);

        writer.WriteStartElement("numFmts");
        writer.WriteAttributeString("count", "1");
        writer.WriteStartElement("numFmt");
        writer.WriteAttributeString("numFmtId", "164");
        writer.WriteAttributeString("formatCode", "#,##0");
        writer.WriteEndElement();
        writer.WriteEndElement();

        // 0 內文、1 標題、2 脈絡、3 表頭、4 連結、5 等寬、6 序號。
        writer.WriteStartElement("fonts");
        writer.WriteAttributeString("count", "7");
        Font(writer, 12, BodyFont, Ink);
        Font(writer, 20, HeadingFont, Ink);
        Font(writer, 12, BodyFont, Secondary);
        Font(writer, 12, HeadingFont, Ink);
        Font(writer, 12, BodyFont, LinkBlue);
        Font(writer, 12, CodeFont, CodeInk);
        Font(writer, 12, BodyFont, Tertiary);
        writer.WriteEndElement();

        // 0、1 是 Excel 保留的兩個；儲存格本身不填色，隔列淡底在 dxfs。
        writer.WriteStartElement("fills");
        writer.WriteAttributeString("count", "2");
        Fill(writer, "none", null);
        Fill(writer, "gray125", null);
        writer.WriteEndElement();

        // 0 無、1 表頭下緣。
        writer.WriteStartElement("borders");
        writer.WriteAttributeString("count", "2");
        writer.WriteStartElement("border");
        writer.WriteEndElement();
        BottomBorder(writer, Ink);
        writer.WriteEndElement();

        writer.WriteStartElement("cellStyleXfs");
        writer.WriteAttributeString("count", "1");
        writer.WriteStartElement("xf");
        writer.WriteAttributeString("numFmtId", "0");
        writer.WriteAttributeString("fontId", "0");
        writer.WriteAttributeString("fillId", "0");
        writer.WriteAttributeString("borderId", "0");
        writer.WriteEndElement();
        writer.WriteEndElement();

        writer.WriteStartElement("cellXfs");
        writer.WriteAttributeString("count", (Enum.GetValues(typeof(XlsxStyle)).Length + 1).ToString(CultureInfo.InvariantCulture));
        // 第 0 個是沒寫到的格子用的：Excel 拿它畫整頁空白，帶了框線就是滿頁橫線。樣式從 1 起算。
        CellFormat(writer, font: 0, wrap: false);
        CellFormat(writer, font: 0, wrap: true, indent: true);                               // Text
        CellFormat(writer, font: 1, wrap: false);                                            // Title
        CellFormat(writer, font: 2, wrap: false);                                            // Dim
        CellFormat(writer, font: 3, wrap: false, border: 1, indent: true);                   // Header
        CellFormat(writer, font: 4, wrap: false, indent: true);                              // Link
        CellFormat(writer, font: 0, wrap: false, numberFormat: 164, horizontal: "center");   // Number
        CellFormat(writer, font: 0, wrap: false, horizontal: "center");                      // Center
        CellFormat(writer, font: 5, wrap: true, indent: true);                               // Code
        CellFormat(writer, font: 0, wrap: false);                                            // Plain
        CellFormat(writer, font: 6, wrap: false, horizontal: "center");                      // Ordinal
        CellFormat(writer, font: 4, wrap: false);                                            // Navigation
        CellFormat(writer, font: 3, wrap: false, border: 1, horizontal: "center");           // HeaderCenter
        writer.WriteEndElement();

        writer.WriteStartElement("cellStyles");
        writer.WriteAttributeString("count", "1");
        writer.WriteStartElement("cellStyle");
        writer.WriteAttributeString("name", "Normal");
        writer.WriteAttributeString("xfId", "0");
        writer.WriteAttributeString("builtinId", "0");
        writer.WriteEndElement();
        writer.WriteEndElement();

        // 條件式格式的填色：實心填色在 dxf 裡讀的是 bgColor，fgColor 一起寫給其他讀取端。
        writer.WriteStartElement("dxfs");
        writer.WriteAttributeString("count", "1");
        writer.WriteStartElement("dxf");
        writer.WriteStartElement("fill");
        writer.WriteStartElement("patternFill");
        writer.WriteAttributeString("patternType", "solid");
        writer.WriteStartElement("fgColor");
        writer.WriteAttributeString("rgb", BandFill);
        writer.WriteEndElement();
        writer.WriteStartElement("bgColor");
        writer.WriteAttributeString("rgb", BandFill);
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();

        writer.WriteEndElement();
    }

    private static void BottomBorder(XmlWriter writer, string color)
    {
        writer.WriteStartElement("border");
        writer.WriteStartElement("bottom");
        writer.WriteAttributeString("style", "thin");
        writer.WriteStartElement("color");
        writer.WriteAttributeString("rgb", color);
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void Font(XmlWriter writer, double size, string name, string color)
    {
        writer.WriteStartElement("font");
        writer.WriteStartElement("sz");
        writer.WriteAttributeString("val", size.ToString(CultureInfo.InvariantCulture));
        writer.WriteEndElement();
        writer.WriteStartElement("color");
        writer.WriteAttributeString("rgb", color);
        writer.WriteEndElement();

        writer.WriteStartElement("name");
        writer.WriteAttributeString("val", name);
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void Fill(XmlWriter writer, string pattern, string? color)
    {
        writer.WriteStartElement("fill");
        writer.WriteStartElement("patternFill");
        writer.WriteAttributeString("patternType", pattern);
        if (color is not null)
        {
            writer.WriteStartElement("fgColor");
            writer.WriteAttributeString("rgb", color);
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    /// <param name="indent">左邊內縮一格：Excel 沒有儲存格內距，文字貼著框線讀起來擠。</param>
    private static void CellFormat(XmlWriter writer, int font, bool wrap, int fill = 0, int border = 0, int numberFormat = 0,
        string? horizontal = null, bool indent = false, string vertical = "center")
    {
        writer.WriteStartElement("xf");
        writer.WriteAttributeString("numFmtId", numberFormat.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("fontId", font.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("fillId", fill.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("borderId", border.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("xfId", "0");
        if (numberFormat != 0) writer.WriteAttributeString("applyNumberFormat", "1");
        if (font != 0) writer.WriteAttributeString("applyFont", "1");
        if (fill != 0) writer.WriteAttributeString("applyFill", "1");
        if (border != 0) writer.WriteAttributeString("applyBorder", "1");
        writer.WriteAttributeString("applyAlignment", "1");
        writer.WriteStartElement("alignment");
        if (indent)
        {
            writer.WriteAttributeString("horizontal", "left");
            writer.WriteAttributeString("indent", "1");
        }
        else if (horizontal is not null)
        {
            writer.WriteAttributeString("horizontal", horizontal);
        }

        writer.WriteAttributeString("vertical", vertical);
        if (wrap) writer.WriteAttributeString("wrapText", "1");
        writer.WriteEndElement();
        writer.WriteEndElement();
    }
}
