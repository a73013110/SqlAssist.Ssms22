using System.ComponentModel;
using SqlAssist.Metadata.Sampling;

namespace SqlAssist.Ssms22.Preview;

/// <summary>「資料」分頁的一格：複製與搜尋用的原文，以及排成一行的樣子。</summary>
internal sealed class SqlRowSampleCell
{
    /// <summary><c>NULL</c> 照 SSMS 結果窗格的寫法；畫成淡色，才分得出它和剛好寫著 NULL 的文字。</summary>
    [Localizable(false)]
    private const string NullText = "NULL";

    public SqlRowSampleCell(string? value)
    {
        IsNull = value is null;
        Text = value ?? NullText;

        // 清單裡一列只有一行高，換行照畫的話只看得到第一行，後面的字像是不存在。
        Line = Text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
    }

    public bool IsNull { get; }

    public string Text { get; }

    public string Line { get; }
}

/// <summary>「資料」分頁的一列；格子捲到眼前才建，一百多欄的表不必先建兩萬個。</summary>
internal sealed class SqlRowSampleItem
{
    private readonly SqlRowSampleCell?[] _cells;

    public SqlRowSampleItem(SqlRowSampleRow row, int order, int columns)
    {
        Row = row;
        Order = order;
        _cells = new SqlRowSampleCell?[columns];
    }

    public SqlRowSampleRow Row { get; }

    /// <summary>還沒照任何一欄排序時的次序。</summary>
    public int Order { get; }

    public SqlRowSampleCell this[int column] => _cells[column] ??= new SqlRowSampleCell(Row.Text(column));
}
