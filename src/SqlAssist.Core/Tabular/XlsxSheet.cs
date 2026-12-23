using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;

namespace SqlAssist.Core.Tabular;

/// <summary>活頁簿裡的一頁：儲存格、欄寬、凍結的表頭與自動篩選。</summary>
public sealed class XlsxSheet
{
    private readonly SortedDictionary<int, SortedDictionary<int, XlsxCell>> _rows = new();
    private readonly SortedDictionary<int, double> _widths = new();
    private readonly SortedDictionary<int, double> _heights = new();

    internal XlsxSheet(string name)
    {
        Name = name;
    }

    /// <summary>Excel 上看到的頁名；已經照規則改寫並去重。</summary>
    public string Name { get; }

    /// <summary>凍結在上面的列數；0 是不凍結。</summary>
    public int FrozenRows { get; set; }

    /// <summary>顯示格線；關掉時只剩樣式自己畫的框線。</summary>
    public bool ShowGridLines { get; set; } = true;

    /// <summary>頁籤的顏色（<c>AARRGGBB</c>）；null 是 Excel 的預設。</summary>
    public string? TabColor { get; set; }

    /// <summary>列印成橫向、寬度縮成一頁：欄位多的表直印時會被切成好幾頁。</summary>
    public bool PrintLandscapeFitWidth { get; set; }

    /// <summary>列高，以點為單位；沒設的列由 Excel 依內容決定（換行的說明自己長高）。</summary>
    public void SetHeight(int row, double points)
    {
        if (row < 1) throw new ArgumentOutOfRangeException(nameof(row));
        if (points <= 0) throw new ArgumentOutOfRangeException(nameof(points));
        _heights[row] = points;
    }

    /// <summary>自動篩選的範圍（列、欄都從 1 數）；null 是不篩選。</summary>
    public (int FirstRow, int FirstColumn, int LastRow, int LastColumn)? FilterRange { get; private set; }

    /// <summary>欄寬，以 Excel 的字元寬為單位；欄從 1 數。</summary>
    public void SetWidth(int column, double width)
    {
        if (column < 1) throw new ArgumentOutOfRangeException(nameof(column));
        _widths[column] = width;
    }

    /// <summary>寫一格文字；null 或空字串不寫。</summary>
    public void SetText(int row, int column, string? text, XlsxStyle style = XlsxStyle.Text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Put(row, column, XlsxCell.ForText(text!, style));
    }

    public void SetNumber(int row, int column, long value, XlsxStyle style = XlsxStyle.Number) =>
        Put(row, column, XlsxCell.ForNumber(value, style));

    /// <summary>寫一個跳到另一頁 A1 的連結。</summary>
    /// <param name="style">表身裡是 <see cref="XlsxStyle.Link"/>，表外的導覽是 <see cref="XlsxStyle.Navigation"/>。</param>
    public void SetLink(int row, int column, string text, XlsxSheet target, XlsxStyle style = XlsxStyle.Link)
    {
        if (target is null) throw new ArgumentNullException(nameof(target));
        Put(row, column, XlsxCell.ForLink(text, XlsxSheetNames.Quote(target.Name) + "!A1", style));
    }

    public void SetFilter(int firstRow, int firstColumn, int lastRow, int lastColumn)
    {
        if (firstRow < 1 || firstColumn < 1 || lastRow < firstRow || lastColumn < firstColumn) throw new ArgumentOutOfRangeException(nameof(lastRow));
        FilterRange = (firstRow, firstColumn, lastRow, lastColumn);
    }

    /// <summary>隔列淡底的範圍（從第一欄起）；null 是不上底色。</summary>
    public (int FirstRow, int LastRow, int LastColumn)? Banding { get; private set; }

    /// <summary>
    /// 從 <paramref name="firstRow"/> 到 <paramref name="lastRow"/>，第 2、4、6…列上淡底；一列都沒有時不上。
    /// </summary>
    /// <remarks>
    /// 寫成條件式格式而不是每一格填色：填色跟著格子走，使用者一排序或篩選，條紋就亂了。
    /// 公式數的是第一欄到這一列為止<b>看得見</b>的非空格（<c>SUBTOTAL(3, …)</c>），篩掉的列不算，
    /// 所以篩選後仍是一列白一列灰——第一欄因此每一列都要有值（序號）。
    /// </remarks>
    public void SetBanding(int firstRow, int lastRow, int lastColumn)
    {
        if (firstRow < 1 || lastColumn < 1) throw new ArgumentOutOfRangeException(nameof(firstRow));
        Banding = lastRow < firstRow ? null : (firstRow, lastRow, lastColumn);
    }

    /// <summary>打開這一頁時游標停的那一格；null 是 A1。</summary>
    public (int Row, int Column)? SelectedCell { get; set; }

    /// <summary>
    /// 照這一欄表格裡的內容定欄寬，夾在 <paramref name="min"/> 與 <paramref name="max"/> 之間。
    /// </summary>
    /// <remarks>
    /// 空著的欄縮到表頭那麼寬，最右邊那一欄長描述才進得了第一個畫面。標題、脈絡與導覽往右延伸，不算。
    /// 估的是字元寬：全形字算兩格，內縮與篩選鈕另加；寧可寬一點，也不要把短值折成兩行。
    /// </remarks>
    public void FitWidth(int column, double min, double max)
    {
        var widest = 0d;
        foreach (var row in _rows)
        {
            if (!row.Value.TryGetValue(column, out var cell) || !XlsxStyles.InTable(cell.Style)) continue;
            var width = TextWidth.Of(cell.DisplayText) + CellPadding;
            if (XlsxStyles.Indents(cell.Style)) width += IndentWidth;
            if (FilterRange is { } range && range.FirstRow == row.Key) width += FilterButtonWidth;
            if (width > widest) widest = width;
        }

        SetWidth(column, Math.Min(max, Math.Max(min, widest)));
    }

    /// <summary>
    /// 從 <paramref name="firstRow"/> 到 <paramref name="lastRow"/>，照換行的格子估每一列的行數定列高。
    /// </summary>
    /// <remarks>
    /// Excel 自己長高的列只夠塞下字，一列一列貼在一起；每一列上下留白讀起來才鬆。
    /// 列高寫死之後 Excel 不再自己長，所以行數照欄寬估、寧多勿少，描述才不會被切掉一截。
    /// 欄寬要先定好（<see cref="FitWidth"/>）。
    /// </remarks>
    public void FitHeights(int firstRow, int lastRow, double lineHeight, double padding)
    {
        for (var row = firstRow; row <= lastRow; row++)
        {
            if (!_rows.TryGetValue(row, out var cells)) continue;
            var lines = 1;
            foreach (var cell in cells)
            {
                if (!XlsxStyles.Wraps(cell.Value.Style)) continue;
                var usable = (_widths.TryGetValue(cell.Key, out var width) ? width : DefaultWidth) - IndentWidth - CellPadding;
                lines = Math.Max(lines, XlsxCell.LineCount(cell.Value.Text, usable));
            }

            SetHeight(row, Math.Min(MaxHeight, lines * lineHeight + padding));
        }
    }

    /// <summary>Excel 收得下的最高一列；描述長到超過時，全文要點進那一格才看得到。</summary>
    private const double MaxHeight = 409;

    /// <summary>Excel 沒設欄寬時的寬。</summary>
    private const double DefaultWidth = 8.43;

    /// <summary>格子左右的留白（字元寬）。</summary>
    private const double CellPadding = 1.5;

    /// <summary>內縮一格的寬。</summary>
    private const double IndentWidth = 1.5;

    /// <summary>表頭右側篩選鈕佔的寬。</summary>
    private const double FilterButtonWidth = 2.5;

    private void Put(int row, int column, XlsxCell cell)
    {
        if (row < 1) throw new ArgumentOutOfRangeException(nameof(row));
        if (column < 1) throw new ArgumentOutOfRangeException(nameof(column));
        if (!_rows.TryGetValue(row, out var cells)) _rows[row] = cells = new SortedDictionary<int, XlsxCell>();
        cells[column] = cell;
    }

    /// <remarks>
    /// 部件裡的子元素順序是結構描述規定的：sheetPr → sheetViews → cols → sheetData → autoFilter
    /// → conditionalFormatting → hyperlinks → pageMargins → pageSetup。
    /// </remarks>
    internal void Write(XmlWriter writer)
    {
        const string main = XlsxWorkbook.MainNamespace;
        writer.WriteStartElement("worksheet", main);

        if (TabColor is not null || PrintLandscapeFitWidth)
        {
            writer.WriteStartElement("sheetPr", main);
            if (TabColor is not null)
            {
                writer.WriteStartElement("tabColor", main);
                writer.WriteAttributeString("rgb", TabColor);
                writer.WriteEndElement();
            }

            if (PrintLandscapeFitWidth)
            {
                writer.WriteStartElement("pageSetUpPr", main);
                writer.WriteAttributeString("fitToPage", "1");
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        writer.WriteStartElement("sheetViews", main);
        writer.WriteStartElement("sheetView", main);
        if (!ShowGridLines) writer.WriteAttributeString("showGridLines", "0");
        writer.WriteAttributeString("workbookViewId", "0");
        if (FrozenRows > 0)
        {
            writer.WriteStartElement("pane", main);
            writer.WriteAttributeString("ySplit", FrozenRows.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("topLeftCell", XlsxCell.Reference(FrozenRows + 1, 1));
            writer.WriteAttributeString("activePane", "bottomLeft");
            writer.WriteAttributeString("state", "frozen");
            writer.WriteEndElement();
        }

        if (SelectedCell is { } selected)
        {
            var cell = XlsxCell.Reference(selected.Row, selected.Column);
            writer.WriteStartElement("selection", main);
            if (FrozenRows > 0) writer.WriteAttributeString("pane", "bottomLeft");
            writer.WriteAttributeString("activeCell", cell);
            writer.WriteAttributeString("sqref", cell);
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();

        if (_widths.Count > 0)
        {
            writer.WriteStartElement("cols", main);
            foreach (var pair in _widths)
            {
                writer.WriteStartElement("col", main);
                var index = pair.Key.ToString(CultureInfo.InvariantCulture);
                writer.WriteAttributeString("min", index);
                writer.WriteAttributeString("max", index);
                writer.WriteAttributeString("width", pair.Value.ToString("0.##", CultureInfo.InvariantCulture));
                writer.WriteAttributeString("customWidth", "1");
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        var links = new List<(string Reference, string Location, string Display)>();
        writer.WriteStartElement("sheetData", main);
        var rows = new SortedSet<int>(_rows.Keys);
        rows.UnionWith(_heights.Keys);
        foreach (var index in rows)
        {
            writer.WriteStartElement("row", main);
            writer.WriteAttributeString("r", index.ToString(CultureInfo.InvariantCulture));
            if (_heights.TryGetValue(index, out var height))
            {
                writer.WriteAttributeString("ht", height.ToString("0.##", CultureInfo.InvariantCulture));
                writer.WriteAttributeString("customHeight", "1");
            }

            if (_rows.TryGetValue(index, out var cells))
            {
                foreach (var cell in cells)
                {
                    var reference = XlsxCell.Reference(index, cell.Key);
                    cell.Value.Write(writer, reference);
                    if (cell.Value.Location is { } location) links.Add((reference, location, cell.Value.Text));
                }
            }

            writer.WriteEndElement();
        }

        writer.WriteEndElement();

        if (FilterRange is { } range)
        {
            writer.WriteStartElement("autoFilter", main);
            writer.WriteAttributeString("ref", XlsxCell.Reference(range.FirstRow, range.FirstColumn) + ":" + XlsxCell.Reference(range.LastRow, range.LastColumn));
            writer.WriteEndElement();
        }

        if (Banding is { } band)
        {
            var first = band.FirstRow.ToString(CultureInfo.InvariantCulture);
            writer.WriteStartElement("conditionalFormatting", main);
            writer.WriteAttributeString("sqref", XlsxCell.Reference(band.FirstRow, 1) + ":" + XlsxCell.Reference(band.LastRow, band.LastColumn));
            writer.WriteStartElement("cfRule", main);
            writer.WriteAttributeString("type", "expression");
            writer.WriteAttributeString("dxfId", "0");
            writer.WriteAttributeString("priority", "1");
            writer.WriteElementString("formula", main, "MOD(SUBTOTAL(3,$A$" + first + ":$A" + first + "),2)=0");
            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        if (links.Count > 0)
        {
            writer.WriteStartElement("hyperlinks", main);
            foreach (var (reference, location, display) in links)
            {
                writer.WriteStartElement("hyperlink", main);
                writer.WriteAttributeString("ref", reference);
                writer.WriteAttributeString("location", location);
                writer.WriteAttributeString("display", XlsxCell.Clean(display));
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        if (PrintLandscapeFitWidth)
        {
            writer.WriteStartElement("pageMargins", main);
            writer.WriteAttributeString("left", "0.5");
            writer.WriteAttributeString("right", "0.5");
            writer.WriteAttributeString("top", "0.6");
            writer.WriteAttributeString("bottom", "0.6");
            writer.WriteAttributeString("header", "0.3");
            writer.WriteAttributeString("footer", "0.3");
            writer.WriteEndElement();

            // 寬度一頁、高度不限：fitToHeight 寫 0，長表照樣往下分頁，不會被縮成一頁讀不到。
            writer.WriteStartElement("pageSetup", main);
            writer.WriteAttributeString("orientation", "landscape");
            writer.WriteAttributeString("fitToWidth", "1");
            writer.WriteAttributeString("fitToHeight", "0");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }
}
