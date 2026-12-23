using System;
using System.IO;
using System.Threading.Tasks;
using SqlAssist.Core.Storage;
using Xunit;

namespace SqlAssist.Core.Tests.Storage;

public sealed class AtomicFileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "SqlAssist.AtomicFile." + Guid.NewGuid().ToString("N"));

    private string Target => Path.Combine(_folder, "Loan.xlsx");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void 新檔連同資料夾一起建立_既有的整份換掉()
    {
        AtomicFile.Write(Target, stream => stream.WriteByte(1));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Target));

        AtomicFile.Write(Target, stream => stream.WriteByte(2));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(Target));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void 寫到一半失敗時原檔不動也不留暫存檔()
    {
        AtomicFile.Write(Target, stream => stream.WriteByte(1));

        Assert.Throws<OperationCanceledException>(() => AtomicFile.Write(Target, stream =>
        {
            stream.WriteByte(9);
            throw new OperationCanceledException();
        }));

        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Target));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task 別人寫檔失敗時原檔也不動()
    {
        AtomicFile.Write(Target, stream => stream.WriteByte(1));

        await Assert.ThrowsAsync<IOException>(() => AtomicFile.WriteAsync<int>(Target, async temporary =>
        {
            Assert.False(File.Exists(temporary));
            File.WriteAllBytes(temporary, new byte[] { 9 });
            await Task.Yield();
            throw new IOException();
        }));

        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Target));
        Assert.Single(Directory.GetFiles(_folder));

        Assert.Equal(2, await AtomicFile.WriteAsync(Target, temporary =>
        {
            File.WriteAllBytes(temporary, new byte[] { 2 });
            return Task.FromResult(2);
        }));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(Target));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void 目的檔被別的程式開著時是檔案失敗_原檔不動()
    {
        AtomicFile.Write(Target, stream => stream.WriteByte(1));

        using (new FileStream(Target, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var failure = Assert.ThrowsAny<Exception>(() => AtomicFile.Write(Target, stream => stream.WriteByte(2)));
            Assert.True(AtomicFile.IsFailure(failure));
        }

        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Target));
        Assert.Single(Directory.GetFiles(_folder));
    }
}
