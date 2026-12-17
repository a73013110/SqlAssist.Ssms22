using SqlAssist.Core.Connections;
using Xunit;

namespace SqlAssist.Core.Tests.Connections;

public sealed class SqlEditorMonikersTests
{
    [Fact]
    public void SavedAsWindowIsStillKnownByItsOriginalMoniker()
    {
        (string, string)[] editors =
        {
            ("Loan.sql - (local).Library (sa (52))", @"C:\Temp\SQLQuery1.sql"),
            ("SQLQuery2.sql - (local).Library (sa (53))", @"C:\Temp\SQLQuery2.sql"),
        };

        Assert.Equal(@"C:\Temp\SQLQuery1.sql", SqlEditorMonikers.ByCaption(editors, "Loan.sql - (local).Library (sa (52))"));
    }

    [Fact]
    public void AmbiguousCaptionHasNoMoniker()
    {
        (string, string)[] editors =
        {
            ("Loan.sql", @"C:\A\Loan.sql"),
            ("Loan.sql", @"C:\B\Loan.sql"),
        };

        Assert.Null(SqlEditorMonikers.ByCaption(editors, "Loan.sql"));
    }

    [Fact]
    public void CaptionMustMatchExactly()
    {
        (string, string)[] editors = { ("Loan.sql", @"C:\A\Loan.sql") };

        Assert.Null(SqlEditorMonikers.ByCaption(editors, "loan.sql"));
        Assert.Null(SqlEditorMonikers.ByCaption(null, "Loan.sql"));
    }
}
