using System;
using System.Collections.Generic;
using System.Linq;
using SqlAssist.Core.Sampling;
using SqlAssist.Metadata.Model;

namespace SqlAssist.Metadata.Sampling;

/// <summary>可以看資料的物件：讀哪些欄位、有沒有資料頁可以抽、哪些欄位有索引可以找。</summary>
public sealed class SqlRowSampleSource
{
    private readonly HashSet<string> _seekableColumns;

    public SqlRowSampleSource(SqlObjectStructure structure)
    {
        if (structure is null) throw new ArgumentNullException(nameof(structure));
        if (!Supports(structure)) throw new ArgumentException(structure.Object.Kind.ToString(), nameof(structure));

        Object = structure.Object;
        // 暫存資料表沒有記憶體最佳化或外部資料表那些形式。
        HasRowPages = IsSessionBound || (Object.Kind == SqlObjectKind.Table && structure.Storage.HasRowPages);

        var encrypted = new HashSet<string>(
            structure.ColumnProtections.Where(item => item.EncryptionKeyName is not null).Select(item => item.ColumnName),
            StringComparer.OrdinalIgnoreCase);

        // 主索引鍵排最前面：往右捲的時候，靠它才看得出現在是哪一列。
        Columns = structure.Columns
            .Where(SqlRowSampleColumn.CanSelect)
            .OrderByDescending(column => column.IsPrimaryKey)
            .Select(column => SqlRowSampleColumn.Create(column, encrypted.Contains(column.Name)))
            .ToArray();
        KeyColumnCount = Columns.Count(column => column.Column.IsPrimaryKey);

        // 篩選索引只涵蓋一部分的列，條件落在外面時照樣要整張讀。
        _seekableColumns = new HashSet<string>(
            structure.Indexes
                .Where(index => index.Form == SqlIndexForm.Rowstore && index.FilterDefinition is null && index.Columns.Count > 0)
                .Select(index => index.Columns[0].Name),
            StringComparer.OrdinalIgnoreCase);
    }

    public SqlObjectInfo Object { get; }

    /// <summary>只有建立它的那條連線看得到，得借查詢視窗自己的連線來讀。</summary>
    /// <remarks><c>##</c> 開頭的別條連線也看得到，照樣走這一條：少一種讀法，看到的又與使用者自己查的相同。</remarks>
    public bool IsSessionBound => Object.Kind == SqlObjectKind.TemporaryTable;

    /// <summary>主索引鍵在最前面，其餘照資料表的次序。</summary>
    public IReadOnlyList<SqlRowSampleColumn> Columns { get; }

    /// <summary><see cref="Columns"/> 開頭有幾欄是主索引鍵。</summary>
    public int KeyColumnCount { get; }

    /// <summary>資料放在一頁一頁的資料檔裡，可以只抽其中幾頁。</summary>
    /// <remarks>檢視、記憶體最佳化與外部資料表都不行。</remarks>
    internal bool HasRowPages { get; }

    /// <summary>
    /// 這個物件看不看得到資料：已經有列放在那裡的才有。
    /// </summary>
    /// <remarks>
    /// 只讀現成的列，不替使用者執行他的程式。資料表變數在那一批跑完時就沒了，CTE 只活在一句話裡，
    /// 要看到資料都得重跑他寫的東西，而那段程式可能寫入資料。
    ///
    /// 連結伺服器上的不列：抽頁與估計列數都要在那一台上做，從這一台只能把整張表拉過來。
    ///
    /// 暫存資料表不看有沒有欄位：手上那一份來自指令碼，常常讀不出來，真正的欄位讀的時候才問。
    /// </remarks>
    public static bool Supports(SqlObjectStructure structure)
    {
        if (structure is null) throw new ArgumentNullException(nameof(structure));

        return structure.Object.ServerName is null && structure.Object.Kind switch
        {
            SqlObjectKind.Table or SqlObjectKind.View => structure.Columns.Count > 0,
            SqlObjectKind.TemporaryTable => true,
            _ => false
        };
    }

    /// <summary>同一張表、欄位也一樣；畫面靠它決定要不要留著使用者調過的欄寬與排序。</summary>
    public bool HasSameShape(SqlRowSampleSource? other) =>
        ReferenceEquals(this, other) ||
        (other is not null &&
         string.Equals(Object.QualifiedName, other.Object.QualifiedName, StringComparison.OrdinalIgnoreCase) &&
         KeyColumnCount == other.KeyColumnCount &&
         Columns.Select(ShapeOf).SequenceEqual(other.Columns.Select(ShapeOf)));

    private static (string Name, string Type, string? Description) ShapeOf(SqlRowSampleColumn column) =>
        (column.Name, column.Column.DataType, column.Column.Description);

    /// <summary>條件有索引可以找，不管表多大都不必整張讀。</summary>
    internal bool CanSeek(SqlRowCondition condition) => condition.SeekColumns.Any(_seekableColumns.Contains);
}
