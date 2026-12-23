using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Xml;

namespace SqlAssist.Core.Tabular;

/// <summary>
/// 最小的 Office Open XML 活頁簿寫入器：文字、整數、頁內連結、凍結表頭、自動篩選、隔列淡底、
/// 依內容估的欄寬與列高、格線、頁籤色、開檔游標與列印版面。
/// </summary>
/// <remarks>
/// 不拉第三方套件：要的只是「一張表一頁，表頭凍結可篩選」，整份格式寫起來是幾個固定的 XML 部件。
/// 字串一律寫成內嵌字串（<c>inlineStr</c>），不建共用字串表——匯出的是說明文字，重複的少，
/// 少一個部件就少一份要對齊的索引。
///
/// 一頁一頁寫進壓縮串流，寫完一頁回報一次進度；取消時丟 <see cref="OperationCanceledException"/>，
/// 呼叫端負責丟掉寫了一半的檔案。
/// </remarks>
public sealed class XlsxWorkbook
{
    internal const string MainNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelationshipNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private readonly List<XlsxSheet> _sheets = new();
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<XlsxSheet> Sheets => _sheets;

    /// <summary>加一頁；名稱照 Excel 的規則改寫並去重，回傳的那一頁帶著實際的名稱。</summary>
    public XlsxSheet AddSheet(string name)
    {
        var sheet = new XlsxSheet(XlsxSheetNames.MakeUnique(name, _names));
        _names.Add(sheet.Name);
        _sheets.Add(sheet);
        return sheet;
    }

    /// <summary>整份寫進 <paramref name="output"/>；每寫完一頁呼叫一次 <paramref name="sheetWritten"/>（從 1 數）。</summary>
    [Localizable(false)]
    public void Save(Stream output, Action<int>? sheetWritten, CancellationToken cancellationToken)
    {
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (_sheets.Count == 0) throw new InvalidOperationException("活頁簿至少要有一頁。");

        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        WritePart(archive, "[Content_Types].xml", WriteContentTypes);
        WritePart(archive, "_rels/.rels", WriteRootRelationships);
        WritePart(archive, "xl/workbook.xml", WriteWorkbook);
        WritePart(archive, "xl/_rels/workbook.xml.rels", WriteWorkbookRelationships);
        WritePart(archive, "xl/styles.xml", XlsxStyleSheet.Write);

        for (var i = 0; i < _sheets.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sheet = _sheets[i];
            WritePart(archive, "xl/worksheets/sheet" + (i + 1).ToString(CultureInfo.InvariantCulture) + ".xml", writer => sheet.Write(writer));
            sheetWritten?.Invoke(i + 1);
        }
    }

    private static void WritePart(ZipArchive archive, string path, Action<XmlWriter> write)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CheckCharacters = false });
        writer.WriteStartDocument(standalone: true);
        write(writer);
        writer.WriteEndDocument();
    }

    private void WriteContentTypes(XmlWriter writer)
    {
        writer.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
        Default(writer, "rels", "application/vnd.openxmlformats-package.relationships+xml");
        Default(writer, "xml", "application/xml");
        Override(writer, "/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
        Override(writer, "/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
        for (var i = 1; i <= _sheets.Count; i++)
        {
            Override(writer, "/xl/worksheets/sheet" + i.ToString(CultureInfo.InvariantCulture) + ".xml",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
        }

        writer.WriteEndElement();

        static void Default(XmlWriter writer, string extension, string type)
        {
            writer.WriteStartElement("Default");
            writer.WriteAttributeString("Extension", extension);
            writer.WriteAttributeString("ContentType", type);
            writer.WriteEndElement();
        }

        static void Override(XmlWriter writer, string part, string type)
        {
            writer.WriteStartElement("Override");
            writer.WriteAttributeString("PartName", part);
            writer.WriteAttributeString("ContentType", type);
            writer.WriteEndElement();
        }
    }

    private static void WriteRootRelationships(XmlWriter writer)
    {
        writer.WriteStartElement("Relationships", "http://schemas.openxmlformats.org/package/2006/relationships");
        Relationship(writer, "rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument", "xl/workbook.xml");
        writer.WriteEndElement();
    }

    private void WriteWorkbookRelationships(XmlWriter writer)
    {
        writer.WriteStartElement("Relationships", "http://schemas.openxmlformats.org/package/2006/relationships");
        for (var i = 1; i <= _sheets.Count; i++)
        {
            Relationship(writer, "rId" + i.ToString(CultureInfo.InvariantCulture),
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet",
                "worksheets/sheet" + i.ToString(CultureInfo.InvariantCulture) + ".xml");
        }

        Relationship(writer, "rId" + (_sheets.Count + 1).ToString(CultureInfo.InvariantCulture),
            "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles", "styles.xml");
        writer.WriteEndElement();
    }

    private static void Relationship(XmlWriter writer, string id, string type, string target)
    {
        writer.WriteStartElement("Relationship");
        writer.WriteAttributeString("Id", id);
        writer.WriteAttributeString("Type", type);
        writer.WriteAttributeString("Target", target);
        writer.WriteEndElement();
    }

    /// <summary>
    /// 活頁簿：頁的清單，以及每一頁自動篩選範圍的隱藏名稱。
    /// </summary>
    /// <remarks>
    /// <c>_xlnm._FilterDatabase</c> 不寫的話 Excel 照樣打得開，但另存或排序之後篩選按鈕會掉；
    /// 那是 Excel 自己存檔時一定會寫的那一個名稱。
    /// </remarks>
    private void WriteWorkbook(XmlWriter writer)
    {
        writer.WriteStartElement("workbook", MainNamespace);
        writer.WriteAttributeString("xmlns", "r", null, RelationshipNamespace);
        writer.WriteStartElement("sheets", MainNamespace);
        for (var i = 0; i < _sheets.Count; i++)
        {
            writer.WriteStartElement("sheet", MainNamespace);
            writer.WriteAttributeString("name", _sheets[i].Name);
            writer.WriteAttributeString("sheetId", (i + 1).ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("id", RelationshipNamespace, "rId" + (i + 1).ToString(CultureInfo.InvariantCulture));
            writer.WriteEndElement();
        }

        writer.WriteEndElement();

        var filtered = false;
        for (var i = 0; i < _sheets.Count; i++)
        {
            if (_sheets[i].FilterRange is not { } range) continue;
            if (!filtered)
            {
                writer.WriteStartElement("definedNames", MainNamespace);
                filtered = true;
            }

            writer.WriteStartElement("definedName", MainNamespace);
            writer.WriteAttributeString("name", "_xlnm._FilterDatabase");
            writer.WriteAttributeString("localSheetId", i.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("hidden", "1");
            writer.WriteString(XlsxSheetNames.Quote(_sheets[i].Name) + "!" + XlsxCell.Absolute(range));
            writer.WriteEndElement();
        }

        if (filtered) writer.WriteEndElement();
        writer.WriteEndElement();
    }
}
