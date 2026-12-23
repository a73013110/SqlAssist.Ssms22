using System;
using System.Linq;
using System.Text;
using System.Threading;
using SqlAssist.Core.Completion;
using SqlAssist.Core.Parsing;
using Xunit;

namespace SqlAssist.Core.Tests.Parsing;

/// <summary>
/// 遞迴深度不可以跟著貼進來的文字走。
/// </summary>
/// <remarks>
/// 堆疊用完攔不住，整個 SSMS 直接結束、沒存檔的查詢跟著不見。這裡用小堆疊跑：退化時測試程序會整個結束，
/// 最後一個執行的就是這一類。
/// </remarks>
public sealed class DeepNestingTests
{
    [Theory]
    [InlineData("(SELECT CopyNo FROM dbo.Loan WHERE CopyNo IN ", "")]
    [InlineData("SELECT * FROM (", "")]
    [InlineData("a.", "SELECT ")]
    [InlineData("BEGIN ", "")]
    [InlineData("IF 1 = 1 ", "")]
    [InlineData("SELECT CASE WHEN 1 = 1 THEN ", "")]
    [InlineData("EXEC dbo.usp_Loan\r\n", "")]
    public void 重複幾千層的文字分析得完(string repeated, string head)
    {
        var sql = new StringBuilder(head).Insert(head.Length, repeated, 4000).ToString();
        Exception? failure = null;

        var thread = new Thread(
            () =>
            {
                try
                {
                    SqlCompletionContextAnalyzer.Analyze(sql, sql.Length);
                    var tokens = SqlTokenizer.Tokenize(sql);
                    var scope = SqlScopeAnalyzer.Analyze(sql, tokens, sql.Length);
                    new SqlColumnSourceResolver(sql, tokens).ResolveAvailable(scope.ColumnTables);
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            },
            maxStackSize: 256 * 1024);

        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    /// <summary>SQL Server 收得下的 32 層子查詢，最外層的別名仍然看得見。</summary>
    [Fact]
    public void 三十二層以內看得見最外層的別名()
    {
        var sql = "SELECT 1 FROM dbo.Lib_Reader outermost WHERE EXISTS " +
            string.Concat(Enumerable.Repeat("(SELECT 1 FROM dbo.Loan l WHERE EXISTS ", 31)) + "(SELECT 1 FROM dbo.Loan i WHERE ";

        Assert.True(SqlScopeAnalyzer.Analyze(sql, sql.Length).TryResolve("outermost", out var table));
        Assert.Equal("Lib_Reader", table.ObjectName);
    }
}
