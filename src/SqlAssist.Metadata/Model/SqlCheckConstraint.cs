using System.ComponentModel;

namespace SqlAssist.Metadata.Model;

/// <summary>資料表上的一個 <c>CHECK</c> 條件約束。</summary>
public sealed class SqlCheckConstraint : SqlRuleConstraint
{
    [Localizable(false)]
    public SqlCheckConstraint(
        string name,
        string definition,
        bool isDisabled = false,
        bool isNotForReplication = false,
        bool isSystemNamed = false,
        string? columnName = null)
        : base(name, isDisabled, isNotForReplication, isSystemNamed)
    {
        Definition = definition ?? string.Empty;
        ColumnName = columnName;
    }

    /// <summary>括號完整的運算式，例如 <c>([Status]&gt;=(1))</c>。</summary>
    public string Definition { get; }

    /// <summary>寫在單一資料行上的條件約束；寫在資料表層級時為 null。</summary>
    public string? ColumnName { get; }

    public override string ToString() => $"{Name} CHECK {Definition}";
}
