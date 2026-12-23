using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using SqlAssist.Metadata.Querying;

namespace SqlAssist.Metadata.Model;

/// <summary>索引中的一個欄位。</summary>
public sealed class SqlIndexColumn
{
    [Localizable(false)]
    public SqlIndexColumn(string name, bool isDescending = false, bool isIncluded = false)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentException("欄位名稱不可為空。", nameof(name));
        }

        Name = name;
        IsDescending = isDescending;
        IsIncluded = isIncluded;
    }

    public string Name { get; }

    public bool IsDescending { get; }

    /// <summary>是否為 INCLUDE 的非索引鍵欄位。</summary>
    public bool IsIncluded { get; }
}

/// <summary>
/// 索引查詢的一列原始結果。
/// </summary>
/// <remarks>
/// 一個索引會有多列（每個欄位一列），因此讀取與分組刻意分開：
/// <see cref="SqlMetadataReader"/> 只負責把一列對應成這個型別，
/// <see cref="SqlIndexInfo.FromRows"/> 負責合併，兩者都能不連資料庫就測試。
/// </remarks>
public sealed class SqlIndexRow
{
    public SqlIndexRow(
        int indexId,
        string name,
        bool isPrimaryKey,
        bool isUnique,
        bool isUniqueConstraint,
        string typeDescription,
        string? filterDefinition,
        string columnName,
        bool isDescending,
        bool isIncluded,
        SqlIndexOptions? options = null,
        SqlDataSpace? dataSpace = null,
        bool isSystemNamed = false)
    {
        IndexId = indexId;
        Name = name;
        IsPrimaryKey = isPrimaryKey;
        IsUnique = isUnique;
        IsUniqueConstraint = isUniqueConstraint;
        TypeDescription = typeDescription ?? string.Empty;
        FilterDefinition = filterDefinition;
        ColumnName = columnName;
        IsDescending = isDescending;
        IsIncluded = isIncluded;
        Options = options ?? SqlIndexOptions.Default;
        DataSpace = dataSpace;
        IsSystemNamed = isSystemNamed;
    }

    public int IndexId { get; }

    public string Name { get; }

    public bool IsPrimaryKey { get; }

    public bool IsUnique { get; }

    public bool IsUniqueConstraint { get; }

    public string TypeDescription { get; }

    public string? FilterDefinition { get; }

    public string ColumnName { get; }

    public bool IsDescending { get; }

    public bool IsIncluded { get; }

    public SqlIndexOptions Options { get; }

    public SqlDataSpace? DataSpace { get; }

    public bool IsSystemNamed { get; }
}

/// <summary>資料表或索引檢視的單一索引。</summary>
public sealed class SqlIndexInfo
{
    [Localizable(false)]
    public SqlIndexInfo(
        int indexId,
        string name,
        IReadOnlyList<SqlIndexColumn> columns,
        bool isPrimaryKey = false,
        bool isUnique = false,
        bool isUniqueConstraint = false,
        string typeDescription = "NONCLUSTERED",
        string? filterDefinition = null,
        SqlIndexOptions? options = null,
        SqlDataSpace? dataSpace = null,
        bool isSystemNamed = false)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentException("索引名稱不可為空。", nameof(name));
        }

        IndexId = indexId;
        Name = name;
        Columns = columns ?? Array.Empty<SqlIndexColumn>();
        IsPrimaryKey = isPrimaryKey;
        IsUnique = isUnique;
        IsUniqueConstraint = isUniqueConstraint;
        TypeDescription = typeDescription ?? string.Empty;
        Form = FormOf(TypeDescription);
        FilterDefinition = filterDefinition;
        Options = options ?? SqlIndexOptions.Default;
        DataSpace = dataSpace;
        IsSystemNamed = isSystemNamed;
    }

    public int IndexId { get; }

    public string Name { get; }

    /// <summary>索引鍵欄位在前、INCLUDE 欄位在後，順序與查詢回傳一致。</summary>
    public IReadOnlyList<SqlIndexColumn> Columns { get; }

    public bool IsPrimaryKey { get; }

    public bool IsUnique { get; }

    /// <summary>是否為 UNIQUE 條件約束而非單純的唯一索引。</summary>
    public bool IsUniqueConstraint { get; }

    /// <summary>sys.indexes.type_desc，例如 <c>CLUSTERED</c>。</summary>
    public string TypeDescription { get; }

    public SqlIndexForm Form { get; }

    /// <summary>資料表本身照這個索引存放；一個都沒有的資料表是堆積。</summary>
    public bool IsClustered =>
        Form == SqlIndexForm.ClusteredColumnstore || Is(TypeDescription, "CLUSTERED");

    /// <summary>篩選索引的條件；一般索引為 null。</summary>
    public string? FilterDefinition { get; }

    /// <summary>WITH (…) 裡的那幾個選項；查不到時全部是預設值。</summary>
    public SqlIndexOptions Options { get; }

    /// <summary>索引存在哪一個檔案群組或分割配置；查不到時為 null。</summary>
    public SqlDataSpace? DataSpace { get; }

    /// <summary>主索引鍵或唯一條件約束的名稱是引擎自己配的；一般索引永遠是 false。</summary>
    public bool IsSystemNamed { get; }

    /// <summary>把查詢回傳的扁平結果合併成索引清單，順序沿用輸入順序。</summary>
    public static IReadOnlyList<SqlIndexInfo> FromRows(IEnumerable<SqlIndexRow> rows)
    {
        if (rows is null)
        {
            throw new ArgumentNullException(nameof(rows));
        }

        var indexes = new List<SqlIndexInfo>();
        var columns = new List<SqlIndexColumn>();
        SqlIndexRow? current = null;

        foreach (var row in rows)
        {
            if (current is not null && row.IndexId != current.IndexId)
            {
                indexes.Add(Create(current, columns));
                columns = new List<SqlIndexColumn>();
            }

            current = row;
            columns.Add(new SqlIndexColumn(row.ColumnName, row.IsDescending, row.IsIncluded));
        }

        if (current is not null)
        {
            indexes.Add(Create(current, columns));
        }

        return indexes;
    }

    /// <summary>索引鍵欄位的簡短描述，例如 <c>Id ASC, Name DESC</c>。</summary>
    public string DescribeKeyColumns() => JoinColumns(included: false, withDirection: true);

    /// <summary>
    /// 只有索引鍵的欄名，例如 <c>Id, Name</c>。
    /// </summary>
    /// <remarks>給一眼看完的總覽用（結構預覽抬頭的主索引鍵）；排序方向留給列出索引的那一頁。</remarks>
    public string DescribeKeyColumnNames() => JoinColumns(included: false, withDirection: false);

    /// <summary>INCLUDE 欄位的簡短描述；沒有時回傳空字串。</summary>
    public string DescribeIncludedColumns() => JoinColumns(included: true, withDirection: false);

    private string JoinColumns(bool included, bool withDirection)
    {
        var builder = new StringBuilder();

        foreach (var column in Columns)
        {
            if (column.IsIncluded != included)
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(", ");
            }

            builder.Append(column.Name);

            if (withDirection)
            {
                builder.Append(column.IsDescending ? " DESC" : " ASC");
            }
        }

        return builder.ToString();
    }

    /// <summary>索引種類的簡短描述，供清單顯示。</summary>
    public string DescribeKind()
    {
        if (IsPrimaryKey)
        {
            return $"PRIMARY KEY {TypeDescription}";
        }

        if (IsUniqueConstraint)
        {
            return $"UNIQUE CONSTRAINT {TypeDescription}";
        }

        return IsUnique ? $"UNIQUE {TypeDescription}" : TypeDescription;
    }

    private static SqlIndexForm FormOf(string type)
    {
        if (Is(type, "CLUSTERED") || Is(type, "NONCLUSTERED"))
        {
            return SqlIndexForm.Rowstore;
        }

        return Is(type, "CLUSTERED COLUMNSTORE") ? SqlIndexForm.ClusteredColumnstore
            : Is(type, "NONCLUSTERED COLUMNSTORE") ? SqlIndexForm.NonclusteredColumnstore
            : SqlIndexForm.Other;
    }

    private static bool Is(string type, string expected) =>
        string.Equals(type, expected, StringComparison.OrdinalIgnoreCase);

    private static SqlIndexInfo Create(SqlIndexRow row, List<SqlIndexColumn> columns)
    {
        return new SqlIndexInfo(
            row.IndexId,
            row.Name,
            columns,
            row.IsPrimaryKey,
            row.IsUnique,
            row.IsUniqueConstraint,
            row.TypeDescription,
            row.FilterDefinition,
            row.Options,
            row.DataSpace,
            row.IsSystemNamed);
    }

    public override string ToString() => $"{DescribeKind()} {Name} ({DescribeKeyColumns()})";
}
