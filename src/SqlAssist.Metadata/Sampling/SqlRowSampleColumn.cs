using System;
using System.Data.SqlTypes;
using System.Globalization;
using System.Text.RegularExpressions;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Parsing;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.ResultGrid;

namespace SqlAssist.Metadata.Sampling;

/// <summary>
/// 樣本裡的一欄：怎麼向伺服器要、要回來的值怎麼給人看、能不能拿那個值組條件。
/// </summary>
/// <remarks>
/// 三件事是同一個決定的三面，分開寫就會對不上：只向伺服器要了前兩百個字的欄位，
/// 拿畫面上那兩百個字去組 <c>=</c> 條件會跑得動，只是一列都找不到。
/// </remarks>
public sealed class SqlRowSampleColumn
{
    /// <summary>長文字最多要這麼多個字；一格放不下更多，而一列備註可能有好幾 MB。</summary>
    public const int PreviewLength = 200;

    /// <summary>二進位值不超過這個長度才要內容；再長的對著十六進位看不出任何事，只給大小。</summary>
    private const int MaximumBinaryLength = 64;

    /// <summary>.NET 的 <see cref="decimal"/> 裝得下的位數；超過的讀出來會溢位。</summary>
    private const int MaximumDecimalPrecision = 28;

    // 圖形資料表的內部欄位列得出來卻不能選取，任何人選都是錯誤 13908。
    private static readonly Regex GraphInternalColumn = new(
        "^(graph_id|from_obj_id|from_id|to_obj_id|to_id)_[0-9A-F]{32}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly Form _form;
    private readonly ResultGridColumn _literal;

    private SqlRowSampleColumn(SqlColumnInfo column, Form form)
    {
        Column = column;
        _form = form;
        _literal = new ResultGridColumn(column.Name, column.DataType);
    }

    private enum Form
    {
        /// <summary>原樣讀回來，畫面上的就是完整的值。</summary>
        Value,

        /// <summary>位數太多，走文字讀回來再還原成 <see cref="SqlDecimal"/>。</summary>
        WideDecimal,

        /// <summary>長文字的前面一段。</summary>
        LongText,

        /// <summary>伺服器轉成文字的樣子；與原本的值不是同一個東西，不能拿去比較。</summary>
        Rendered,

        /// <summary>只有大小。</summary>
        ByteCount,

        /// <summary>沒有金鑰就只看得到有沒有值。</summary>
        Encrypted
    }

    public SqlColumnInfo Column { get; }

    public string Name => Column.Name;

    /// <summary>這一欄能不能放進 <c>SELECT</c>。</summary>
    internal static bool CanSelect(SqlColumnInfo column) => !GraphInternalColumn.IsMatch(column.Name);

    internal static SqlRowSampleColumn Create(SqlColumnInfo column, bool isEncrypted) =>
        new(column, isEncrypted ? Form.Encrypted : FormOf(column));

    private static Form FormOf(SqlColumnInfo column)
    {
        var script = column.Script;

        // 使用者自訂型別可能是 CLR 型別，驅動程式手上沒有那個組件就讀不回來；交給伺服器轉成文字。
        if (script.TypeSchemaName is not null) return Form.Rendered;

        switch (SqlTypeName.BaseOf(script.TypeName))
        {
            case "xml":
            case "json":
            case "vector":
            case "sql_variant":
            case "geometry":
            case "geography":
            case "hierarchyid":
                return Form.Rendered;

            case "text":
            case "ntext":
                return Form.LongText;

            case "varchar":
            case "nvarchar":
            case "char":
            case "nchar":
                return script.MaxLength is < 0 or > PreviewLength * 2 ? Form.LongText : Form.Value;

            case "decimal":
            case "numeric":
                return script.Precision > MaximumDecimalPrecision ? Form.WideDecimal : Form.Value;

            case "image":
                return Form.ByteCount;

            case "binary":
            case "varbinary":
                return script.MaxLength is < 0 or > MaximumBinaryLength ? Form.ByteCount : Form.Value;

            default:
                return Form.Value;
        }
    }

    /// <summary><c>SELECT</c> 清單裡的那一段。</summary>
    internal string Projection
    {
        get
        {
            var name = SqlIdentifier.Quote(Name);

            switch (_form)
            {
                case Form.WideDecimal:
                    return "CONVERT(varchar(50), " + name + ")";

                // 多要一個字：拿得到就代表後面還有，不必為每一格另外問長度。
                case Form.LongText:
                    return Preview(name);

                case Form.Rendered:
                    return Preview(Render(name));

                case Form.ByteCount:
                    return "DATALENGTH(" + name + ")";

                case Form.Encrypted:
                    return "CONVERT(bit, CASE WHEN " + name + " IS NULL THEN NULL ELSE 1 END)";

                default:
                    return name;
            }
        }
    }

    private static string Preview(string expression) =>
        "SUBSTRING(" + expression + ", 1, " + (PreviewLength + 1).ToString(CultureInfo.InvariantCulture) + ")";

    private string Render(string name)
    {
        // 121 讓日期寫成 ISO 而不是「Mar  4 2024」。
        var styled = "CONVERT(nvarchar(max), " + name + ", 121)";

        return Column.Script.TypeSchemaName is not null ? styled : SqlTypeName.BaseOf(Column.Script.TypeName) switch
        {
            // 這三種不收樣式引數。
            "xml" or "json" or "vector" => "CONVERT(nvarchar(max), " + name + ")",

            // 裝著二進位值時 121 是錯誤 281，一列就讓整條查詢失敗；1 是十六進位。
            "sql_variant" => "CASE WHEN SQL_VARIANT_PROPERTY(" + name + ", 'BaseType') IN ('binary', 'varbinary') " +
                "THEN CONVERT(nvarchar(max), CONVERT(varbinary(8000), " + name + "), 1) ELSE " + styled + " END",

            _ => styled
        };
    }

    /// <summary>
    /// 同一個值算得出 <c>CHECKSUM</c> 而且便宜的欄位；隨機篩選要一個隨資料列變動的引數。
    /// </summary>
    internal bool CanSeedRandom => _form is Form.Value or Form.WideDecimal;

    /// <summary>把讀回來的值整理成之後要用的樣子；<c>NULL</c> 一律是 null。</summary>
    internal object? Normalize(object? value)
    {
        if (SqlValueLiteral.IsNullValue(value)) return null;
        if (_form == Form.WideDecimal) return SqlDecimal.Parse((string)value!);

        // 定長文字補滿的空白不是資料，而且 = 本來就不看結尾的空白。
        return value is string text && SqlTypeName.BaseOf(Column.Script.TypeName) is "char" or "nchar"
            ? text.TrimEnd(' ')
            : value;
    }

    /// <summary>值寫成給人看的文字；<c>NULL</c> 回 null，讓畫面分得出它和空字串。</summary>
    public string? Display(object? value)
    {
        if (value is null) return null;

        switch (_form)
        {
            case Form.ByteCount:
                return ResultGridText.CellBytes(Convert.ToInt64(value, CultureInfo.InvariantCulture));

            case Form.Encrypted:
                return RowSampleText.Encrypted;
        }

        return value switch
        {
            string text => IsTruncated(text) ? text.Substring(0, PreviewLength) + "…" : text,
            DateTime moment => moment.ToString(
                SqlTypeName.BaseOf(Column.DataType) == "date" ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss.FFFFFFF",
                CultureInfo.InvariantCulture),
            DateTimeOffset moment => moment.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", CultureInfo.InvariantCulture),
            TimeSpan time => new DateTime(time.Ticks).ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            _ => ResultGridCellText.Display(_literal, value, ResultGridTextStyle.Plain)
        };
    }

    private bool IsTruncated(string text) =>
        _form is Form.LongText or Form.Rendered && text.Length > PreviewLength;

    /// <summary>
    /// 「這一欄就是這個值」或「不是這個值」的條件；手上的值不足以比較時為 null。
    /// </summary>
    /// <remarks>
    /// 排除一個值時保留 <c>NULL</c> 的列：<c>c &lt;&gt; 'X'</c> 對 <c>NULL</c> 不成立，
    /// 使用者只說不想看 X，少掉的卻是另外一批。
    /// </remarks>
    public string? BuildCondition(object? value, bool exclude)
    {
        var name = SqlIdentifier.QuoteIfNeeded(Name);

        if (value is null) return name + (exclude ? " IS NOT NULL" : " IS NULL");
        if (!CanCompare(value)) return null;
        if (!SqlValueLiteral.TryFormat(value, Column.DataType, out var literal, out _)) return null;

        if (!exclude) return name + " = " + literal;

        var different = name + " <> " + literal;
        return Column.IsNullable ? "(" + different + " OR " + name + " IS NULL)" : different;
    }

    private bool CanCompare(object value)
    {
        switch (_form)
        {
            case Form.Value:
            case Form.WideDecimal:
                return true;

            // text 與 ntext 不能用 = 比較，即使整段都讀回來了。
            case Form.LongText:
                return SqlTypeName.BaseOf(Column.Script.TypeName) is not ("text" or "ntext") &&
                       !IsTruncated((string)value);

            default:
                return false;
        }
    }
}
