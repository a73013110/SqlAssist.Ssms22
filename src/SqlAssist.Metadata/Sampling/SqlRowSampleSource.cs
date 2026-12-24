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
        if (!Supports(structure.Object)) throw new ArgumentException(structure.Object.Kind.ToString(), nameof(structure));

        Object = structure.Object;
        HasRowPages = Object.Kind == SqlObjectKind.Table && structure.Storage.HasRowPages;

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

    /// <summary>主索引鍵在最前面，其餘照資料表的次序。</summary>
    public IReadOnlyList<SqlRowSampleColumn> Columns { get; }

    /// <summary><see cref="Columns"/> 開頭有幾欄是主索引鍵。</summary>
    public int KeyColumnCount { get; }

    /// <summary>資料放在一頁一頁的資料檔裡，可以只抽其中幾頁。</summary>
    /// <remarks>檢視、記憶體最佳化與外部資料表都不行。</remarks>
    internal bool HasRowPages { get; }

    /// <summary>
    /// 這個物件看不看得到資料；只有資料庫裡的資料表與檢視有。
    /// </summary>
    /// <remarks>
    /// 連結伺服器上的不列：抽頁與估計列數都要在那一台上做，從這一台只能把整張表拉過來。
    /// </remarks>
    public static bool Supports(SqlObjectInfo target)
    {
        if (target is null) throw new ArgumentNullException(nameof(target));
        return target.Kind is SqlObjectKind.Table or SqlObjectKind.View && target.ServerName is null;
    }

    /// <summary>條件有索引可以找，不管表多大都不必整張讀。</summary>
    internal bool CanSeek(SqlRowCondition condition) => condition.SeekColumns.Any(_seekableColumns.Contains);
}
