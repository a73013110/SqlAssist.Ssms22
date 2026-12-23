using System;
using System.Collections.Generic;
using SqlAssist.Core.Localization;
using SqlAssist.Metadata.Formatting;
using SqlAssist.Metadata.Model;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 結構預覽各分頁的資料列：把目錄模型換成一格一格的文字。
/// </summary>
/// <remarks>
/// 屬性就是資料格的欄位路徑，複製、搜尋與空欄收合都照名稱讀它們；沒有值一律是空字串，
/// 不是 null——「整欄都空就收掉」比的是長度。
/// </remarks>
internal static class SqlStructureRows
{
    /// <summary>
    /// 內建對照表的一列。
    /// </summary>
    /// <remarks>
    /// 四個具名屬性而不是索引子：資料格的複製與空欄收合都靠繫結路徑反射屬性，
    /// <c>[0]</c> 這種路徑在那條路上讀不出來，症狀是整張表複製出來一片空白。
    /// </remarks>
    internal sealed class ReferenceRow
    {
        public ReferenceRow(IReadOnlyList<string> cells)
        {
            Cell1 = Cell(cells, 0);
            Cell2 = Cell(cells, 1);
            Cell3 = Cell(cells, 2);
            Cell4 = Cell(cells, 3);
        }

        public string Cell1 { get; }

        public string Cell2 { get; }

        public string Cell3 { get; }

        public string Cell4 { get; }

        private static string Cell(IReadOnlyList<string> cells, int index) =>
            index < cells.Count ? cells[index] : string.Empty;
    }

    internal sealed class ColumnRow
    {
        public ColumnRow(SqlColumnInfo column)
        {
            Ordinal = column.Ordinal;
            Name = column.Name;
            DataType = column.DataType;
            FlagList = PreviewChrome.BuildFlags(column);
            Flags = string.Join(" ", FlagList);
            Description = SqlDescriptionText.Collapse(column.Description) ?? string.Empty;
            Computed = DescribeComputed(column);
            Default = column.DefaultDefinition ?? string.Empty;
        }

        public int Ordinal { get; }

        public string Name { get; }

        public string DataType { get; }

        /// <summary>畫成一列膠囊徽章的旗標。</summary>
        public IReadOnlyList<string> FlagList { get; }

        /// <summary>複製時用的純文字版本；徽章欄不是文字欄，複製要有東西可以讀。</summary>
        public string Flags { get; }

        /// <summary>資料行的 <c>MS_Description</c>；收斂成單行，全文留在 Tooltip 裡。</summary>
        public string Description { get; }

        public string Computed { get; }

        public string Default { get; }

        /// <remarks>
        /// <c>PERSISTED</c> 併進運算式那一欄，不另給徽章：T-SQL 自己就把它寫在
        /// 運算式後面（<c>AS (…) PERSISTED</c>），而它只對計算資料行有意義——
        /// 開一整欄給一個九成九是空的旗標，是那一欄自己不划算。
        /// </remarks>
        private static string DescribeComputed(SqlColumnInfo column)
        {
            if (!column.IsComputed)
            {
                return string.Empty;
            }

            var expression = column.ComputedDefinition ?? "COMPUTED";

            return column.Script.IsPersisted ? expression + " PERSISTED" : expression;
        }
    }

    internal sealed class IndexRow
    {
        public IndexRow(SqlIndexInfo index)
        {
            Name = index.Name;
            Kind = index.DescribeKind();
            KeyColumns = index.DescribeKeyColumns();
            IncludedColumns = index.DescribeIncludedColumns();
            Filter = index.FilterDefinition ?? string.Empty;
            Options = DescribeOptions(index);
            Location = index.DataSpace?.ToString() ?? string.Empty;
        }

        public string Name { get; }

        public string Kind { get; }

        public string KeyColumns { get; }

        public string IncludedColumns { get; }

        public string Filter { get; }

        /// <summary>停用狀態，以及與預設值不同的那幾個 <c>WITH</c> 選項。</summary>
        public string Options { get; }

        /// <summary>檔案群組，或分割配置加上分割資料行。</summary>
        public string Location { get; }

        /// <remarks>
        /// 停用與選項擺同一欄：兩者都在回答「這個索引跟預設的不一樣在哪裡」，
        /// 分成兩欄的話那兩欄有九成的列都是空的。哪些算預設值由
        /// <see cref="SqlIndexOptions.DescribeNonDefaults"/> 回答，這裡不再判斷一次。
        ///
        /// 停用寫在最前面：它不是一個選項，是「這個索引現在沒有資料」。
        /// </remarks>
        private static string DescribeOptions(SqlIndexInfo index)
        {
            var options = index.Options.DescribeNonDefaults();

            if (!index.Options.IsDisabled)
            {
                return string.Join(", ", options);
            }

            return options.Count == 0
                ? DisabledText
                : DisabledText + PreviewText.PartSeparator + string.Join(", ", options);
        }
    }

    internal sealed class ForeignKeyRow
    {
        public ForeignKeyRow(SqlForeignKeyInfo foreignKey)
        {
            Name = foreignKey.Name;
            Columns = foreignKey.DescribeColumns();
            Actions = foreignKey.DescribeActions();
            State = DescribeState(foreignKey);
        }

        public string Name { get; }

        public string Columns { get; }

        public string Actions { get; }

        public string State { get; }
    }

    internal sealed class ParameterRow
    {
        public ParameterRow(SqlParameterInfo parameter)
        {
            Ordinal = parameter.Ordinal;
            Name = parameter.Name;
            DataType = parameter.DataType;
            Direction = parameter.IsOutput ? "OUTPUT" : string.Empty;
        }

        /// <summary>參數的順序；照位置傳引數時要的正是這個號碼。</summary>
        public int Ordinal { get; }

        public string Name { get; }

        public string DataType { get; }

        public string Direction { get; }
    }

    internal sealed class CheckRow
    {
        public CheckRow(SqlCheckConstraint constraint)
        {
            Name = constraint.Name;
            Column = constraint.ColumnName ?? string.Empty;
            Definition = constraint.Definition;
            State = DescribeState(constraint);
        }

        public string Name { get; }

        /// <summary>寫在單一資料行上的條件約束；寫在資料表層級時是空的。</summary>
        public string Column { get; }

        public string Definition { get; }

        public string State { get; }

    }

    internal sealed class TriggerRow
    {
        public TriggerRow(SqlTriggerInfo trigger)
        {
            Name = trigger.Name;
            State = DescribeState(trigger);
        }

        public string Name { get; }

        public string State { get; }

        /// <remarks>
        /// 取不到定義要寫出來，不能只是留白：那一句是「這個觸發程序仍然會執行，
        /// 只是這裡看不到它做什麼」，而空白會被讀成「它沒做什麼」。
        /// </remarks>
        private static string DescribeState(SqlTriggerInfo trigger)
        {
            var parts = new List<string>(2);

            if (trigger.IsDisabled)
            {
                parts.Add(DisabledText);
            }

            if (!trigger.CanScript)
            {
                parts.Add(PreviewText.TriggerDefinitionUnavailable);
            }

            return string.Join(PreviewText.PartSeparator, parts);
        }
    }

    /// <summary><c>CHECK</c> 與外來鍵共用的狀態欄。</summary>
    /// <remarks>
    /// 停用一定要標。看的人多半正在問「為什麼這筆資料進得來」，
    /// 而一個停用的條件約束在清單上與啟用的長得一模一樣。
    /// 系統命名也一起標：那種名字每建一次就換一個，照著它寫指令碼會讓
    /// 同一張表在兩個資料庫裡對不起來。
    /// </remarks>
    private static string DescribeState(SqlRuleConstraint constraint)
    {
        var parts = new List<string>(3);

        if (constraint.IsDisabled)
        {
            parts.Add(DisabledText);
        }

        if (constraint.IsNotForReplication)
        {
            parts.Add("NOT FOR REPLICATION");
        }

        if (constraint.IsSystemNamed)
        {
            parts.Add(PreviewText.SystemNamed);
        }

        return string.Join(PreviewText.PartSeparator, parts);
    }

    /// <summary>索引、條件約束與觸發程序共用的停用字樣。</summary>
    private static string DisabledText => CommonText.Disabled;

    public static List<TRow> Map<TSource, TRow>(IReadOnlyList<TSource> source, Func<TSource, TRow> convert)
    {
        var rows = new List<TRow>(source.Count);

        foreach (var item in source)
        {
            rows.Add(convert(item));
        }

        return rows;
    }
}
