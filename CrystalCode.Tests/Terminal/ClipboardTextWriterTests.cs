using System.Diagnostics;
using System.Text;
using CrystalCode.Terminal;
using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class ClipboardTextWriterTests
{
    [Fact]
    public async Task TryWriteAsync_UnicodeAndShellSyntax_ExactBytesOnStdin()
    {
        if (!File.Exists("/usr/bin/cmp"))
        {
            return;
        }
        var bytes = Encoding.UTF8.GetBytes("**中文**\r\n\t`$HOME`\nno trailing newline");
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, bytes);
            var command = new ProcessStartInfo("/usr/bin/cmp") { ArgumentList = { path, "-" } };
            Assert.True(await ClipboardTextWriter.TryWriteAsync(command, bytes, default));
            Assert.Equal([path, "-"], command.ArgumentList);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task TryWriteAsync_MissingHelper_ReturnsFailure()
    {
        var command = new ProcessStartInfo(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        Assert.False(await ClipboardTextWriter.TryWriteAsync(command, [1], default));
    }
}
