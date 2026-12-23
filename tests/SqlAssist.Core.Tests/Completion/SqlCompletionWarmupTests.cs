using System.Threading.Tasks;
using SqlAssist.Core.Completion;
using Xunit;

namespace SqlAssist.Core.Tests.Completion;

public sealed class SqlCompletionWarmupTests
{
    [Fact]
    public async Task RunAsync_走完整條建議路徑不丟例外_而且可以重複呼叫()
    {
        await SqlCompletionWarmup.RunAsync(TestContext.Current.CancellationToken);
        await SqlCompletionWarmup.RunAsync(TestContext.Current.CancellationToken);
    }
}
