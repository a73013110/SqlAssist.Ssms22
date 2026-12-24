using System;
using System.Collections.Generic;
using System.Linq;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Parsing;

namespace SqlAssist.Core.Sampling;

/// <summary>可以打進條件的一個欄位。</summary>
public sealed class SqlConditionColumn
{
    public SqlConditionColumn(string name, string? description)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Description = description;
    }

    public string Name { get; }

    public string? Description { get; }
}

/// <summary>條件列裡正在打的那個欄名：要換掉哪一段、換成什麼。</summary>
/// <remarks>
/// 不重用查詢視窗的補全：那一套要問連線、看整份指令碼、列出所有物件，而這裡能打的欄位
/// 就是眼前這一張表的，已經全部在手上。
/// </remarks>
public sealed class SqlRowConditionCompletion
{
    public static readonly SqlRowConditionCompletion None = new(default, Array.Empty<SqlConditionColumn>());

    private SqlRowConditionCompletion(SqlTextSpan span, IReadOnlyList<SqlConditionColumn> columns)
    {
        Span = span;
        Columns = columns;
    }

    /// <summary>接受建議時要換掉的那一段。</summary>
    public SqlTextSpan Span { get; }

    /// <summary>最像的在前面。</summary>
    public IReadOnlyList<SqlConditionColumn> Columns { get; }

    /// <summary>
    /// 游標左邊正在打的字像哪些欄位；中文說明也算，記不住代碼時可以直接打意思。
    /// </summary>
    /// <remarks>
    /// 沒在打字、在字串或註解裡、在句點後面（那是子查詢別的資料表的欄位）、或已經打完整個欄名時都沒有建議。
    /// </remarks>
    public static SqlRowConditionCompletion Find(string text, int caret, IReadOnlyList<SqlConditionColumn> columns, int maximum)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (columns is null) throw new ArgumentNullException(nameof(columns));
        if (caret < 0 || caret > text.Length) return None;

        var state = SqlLexicalContext.GetState(text, caret, out var opening);
        int start;

        if (state == SqlLexicalState.BracketedIdentifier)
        {
            start = opening;
        }
        else if (state == SqlLexicalState.Code)
        {
            start = caret;
            while (start > 0 && SqlIdentifier.IsIdentifierCharacter(text[start - 1])) start--;
        }
        else
        {
            return None;
        }

        var typed = SqlIdentifier.UnquoteOpening(text.Substring(start, caret - start));
        if (typed.Length == 0 || char.IsDigit(typed[0]) || typed[0] == '@' || IsQualified(text, start)) return None;

        // 打完的 AND、IS 是條件自己的字；剛好含有它的欄名不拿出來干擾，開頭相同的（ORDER、OrderNo）才算。
        var worst = SqlKeywordCatalog.IsReservedIdentifier(typed) ? 0 : 2;

        var matches = columns
            .Select(column => (Column: column, Rank: Rank(column, typed)))
            .Where(item => item.Rank <= worst)
            .OrderBy(item => item.Rank)
            .Take(maximum)
            .Select(item => item.Column)
            .ToArray();

        if (matches.Length == 0 || string.Equals(matches[0].Name, typed, StringComparison.OrdinalIgnoreCase)) return None;

        var end = caret;
        if (state == SqlLexicalState.BracketedIdentifier) end += SqlIdentifier.MeasureClosingBracket(text, caret);
        else while (end < text.Length && SqlIdentifier.IsIdentifierCharacter(text[end])) end++;

        return new SqlRowConditionCompletion(SqlTextSpan.FromBounds(start, end), matches);
    }

    /// <summary>接受一個建議之後的文字與游標位置。</summary>
    public (string Text, int Caret) Accept(string text, SqlConditionColumn column)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (column is null) throw new ArgumentNullException(nameof(column));

        var name = SqlIdentifier.QuoteIfNeeded(column.Name);
        return (text.Substring(0, Span.Start) + name + text.Substring(Span.End), Span.Start + name.Length);
    }

    private static bool IsQualified(string text, int start)
    {
        while (start > 0 && char.IsWhiteSpace(text[start - 1])) start--;
        return start > 0 && text[start - 1] == '.';
    }

    /// <summary>愈小愈像：開頭相同、中間有、說明裡有；都沒有為 null。</summary>
    private static int? Rank(SqlConditionColumn column, string typed)
    {
        var index = column.Name.IndexOf(typed, StringComparison.OrdinalIgnoreCase);
        if (index == 0) return 0;
        if (index > 0) return 1;

        return column.Description?.IndexOf(typed, StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : null;
    }
}
