using System.Diagnostics;

using Xunit;

namespace CrystalCode.Tests;

public sealed class ProgramTests
{
    [Fact]
    public async Task Main_RejectsAnUnknownOptionBeforeLaunchingTheTerminal()
    {
        using var home = new TemporaryDirectory("crystal-unknown-option-");
        const string unknownOption = "--unknown-terminal-option";
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            ArgumentList = { typeof(Program).Assembly.Location, "--home", home.Root, unknownOption },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);

            Assert.NotEqual(0, process.ExitCode);
            var diagnostic = await output + await error;
            Assert.Contains("Unknown option", diagnostic, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(unknownOption, diagnostic, StringComparison.Ordinal);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }
}
