using System;
using System.Collections.Generic;
using System.Linq;
using SqlAssist.Core.Sampling;

namespace SqlAssist.Metadata.Sampling;

/// <summary>這一批列是從哪裡來的；畫面上的說明句照它寫。</summary>
public enum SqlRowSampleScope
{
    /// <summary>整張都看過：列數沒到上限就是全部。</summary>
    Whole,

    /// <summary>散在整張表各處的一部分。</summary>
    Random,

    /// <summary>最前面的一段，不保證看得出平常的樣子。</summary>
    First
}

/// <summary>要看哪一批資料。</summary>
public sealed class SqlRowSampleRequest
{
    public SqlRowSampleRequest(SqlRowSampleSource source, SqlRowCondition condition, bool searchWhole = false)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Condition = condition ?? throw new ArgumentNullException(nameof(condition));
        SearchWhole = searchWhole;
    }

    public SqlRowSampleSource Source { get; }

    public SqlRowCondition Condition { get; }

    /// <summary>使用者明白說要整張表找；大表會讀得比較久。</summary>
    public bool SearchWhole { get; }

    /// <summary>
    /// 會執行使用者寫的運算式：他打的條件，或資料表定義裡的計算資料行。
    /// </summary>
    /// <remarks>
    /// 其餘的都是我們自己組、欄名核對過的查詢。運算式碰到轉不過去的值時，SQL Server 會回復整個交易，
    /// 而計算資料行光是選取就會算；<c>PERSISTED</c> 的也算在內，它存不存、重不重算由最佳化工具決定。
    /// </remarks>
    internal bool RunsUserExpressions => !Condition.IsEmpty || Source.Columns.Any(column => column.Column.IsComputed);

    /// <summary>讀多久還沒好就停。</summary>
    public int TimeoutSeconds => (Source.IsSessionBound, SearchWhole) switch
    {
        (true, false) => SqlRowSampleLoader.SessionTimeoutSeconds,
        (true, true) => SqlRowSampleLoader.SessionSearchWholeTimeoutSeconds,
        (false, false) => SqlRowSampleLoader.TimeoutSeconds,
        (false, true) => SqlRowSampleLoader.SearchWholeTimeoutSeconds
    };

    internal SqlRowSampleRequest WithSource(SqlRowSampleSource source) => new(source, Condition, SearchWhole);
}

/// <summary>一批資料列，已經照閱讀順序排好。</summary>
public sealed class SqlRowSample
{
    private readonly bool[] _isEmpty;

    internal SqlRowSample(
        SqlRowSampleRequest request, SqlRowSampleScope scope, long? estimatedRows, IReadOnlyList<object?[]> rows)
    {
        Request = request;

        // 從頭取卻沒拿滿，就是全部都在這裡了。
        Scope = scope == SqlRowSampleScope.First && rows.Count < SqlRowSamplePlan.RowLimit ? SqlRowSampleScope.Whole : scope;
        EstimatedRows = estimatedRows;

        var columns = request.Source.Columns;
        var read = rows.Select(values => new SqlRowSampleRow(columns, values)).ToArray();

        Rows = SqlRowRanking.Rank(read.Length, columns.Count, (row, column) => read[row].Text(column))
            .Select(index => read[index])
            .ToArray();

        _isEmpty = Enumerable.Range(0, columns.Count)
            .Select(column => read.Length > 0 && read.All(row => string.IsNullOrWhiteSpace(row.Text(column))))
            .ToArray();
    }

    public SqlRowSampleRequest Request { get; }

    public IReadOnlyList<SqlRowSampleColumn> Columns => Request.Source.Columns;

    public IReadOnlyList<SqlRowSampleRow> Rows { get; }

    public SqlRowSampleScope Scope { get; }

    /// <summary>整張表大約幾列；檢視問不出來，為 null。</summary>
    public long? EstimatedRows { get; }

    /// <summary>拿滿了上限，後面可能還有。</summary>
    public bool IsFull => Rows.Count >= SqlRowSamplePlan.RowLimit;

    /// <summary>有條件、只看過一部分、又沒拿滿：還沒找到的可能在沒看過的那些頁裡。</summary>
    public bool CanSearchWhole => !Request.Condition.IsEmpty && Scope == SqlRowSampleScope.Random && !IsFull;

    /// <summary>再要一次會不會是另一批。</summary>
    public bool CanDrawAgain => Request.Condition.IsEmpty && Scope == SqlRowSampleScope.Random;

    /// <summary>這一批是怎麼來的、代表得了多少；看的人靠它決定能不能下結論。</summary>
    public string Summary
    {
        get
        {
            if (!Request.Condition.IsEmpty)
            {
                return Scope != SqlRowSampleScope.Random
                    ? IsFull ? RowSampleText.MatchesFirst(Rows.Count) : RowSampleText.MatchesAll(Rows.Count)
                    : IsFull ? RowSampleText.MatchesInPart(Rows.Count) : RowSampleText.MatchesInSample(Rows.Count);
            }

            return Scope switch
            {
                SqlRowSampleScope.Whole => RowSampleText.AllRows(Rows.Count),
                SqlRowSampleScope.First => RowSampleText.FirstRows(Rows.Count),
                _ => EstimatedRows is { } total ? RowSampleText.RandomRows(Rows.Count, total) : RowSampleText.RandomRowsOnly(Rows.Count)
            };
        }
    }

    /// <summary>這一欄在這一批裡一個值都沒有；沒有任何列時不算。</summary>
    public bool IsEmptyColumn(int column) => _isEmpty[column];
}

/// <summary>一列：原始值用來排序與組條件，文字用來看。</summary>
public sealed class SqlRowSampleRow
{
    private readonly object?[] _values;
    private readonly string?[] _texts;

    internal SqlRowSampleRow(IReadOnlyList<SqlRowSampleColumn> columns, object?[] values)
    {
        _values = values;
        _texts = new string?[values.Length];

        for (var index = 0; index < values.Length; index++)
        {
            values[index] = columns[index].Normalize(values[index]);
            _texts[index] = columns[index].Display(values[index]);
        }
    }

    public object? Value(int column) => _values[column];

    /// <summary>給人看的文字；<c>NULL</c> 為 null。</summary>
    public string? Text(int column) => _texts[column];

    /// <summary>照原始值比，數字不照字面排；<c>NULL</c> 最小，與 SQL Server 的 <c>ORDER BY</c> 一致。</summary>
    public static int Compare(SqlRowSampleRow left, SqlRowSampleRow right, int column)
    {
        if (left is null) throw new ArgumentNullException(nameof(left));
        if (right is null) throw new ArgumentNullException(nameof(right));

        var first = left._values[column];
        var second = right._values[column];

        if (first is null || second is null) return (first is null ? 0 : 1) - (second is null ? 0 : 1);

        return first is IComparable comparable and not string && first.GetType() == second.GetType()
            ? comparable.CompareTo(second)
            : string.Compare(left._texts[column], right._texts[column], StringComparison.CurrentCultureIgnoreCase);
    }
}
