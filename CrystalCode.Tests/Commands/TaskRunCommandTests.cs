using System.Diagnostics;
using System.Text.Json;

using CrystalCode.Commands;

using Xunit;

namespace CrystalCode.Tests.Commands;

public sealed class TaskRunCommandTests
{
    [Theory]
    [InlineData(null, "missing_task")]
    [InlineData("/status", "slash_command")]
    public async Task JsonFormat_ReportsEarlyFailuresInTheProcess(string? task, string reason)
    {
        using var process = Start(task);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            process.StandardInput.Close();
            await CheckResultAsync(process, 1, reason, timeout.Token);
            Assert.NotEmpty(await process.StandardError.ReadToEndAsync(timeout.Token));
        }
        finally
        {
            StopIfRunning(process);
        }
    }

    [Fact]
    public async Task JsonFormat_SigtermInterruptsAnOpenInputPipe()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        using var process = Start(task: null);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            using var started = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync(timeout.Token))!);
            Assert.Equal("run_started", started.RootElement.GetProperty("type").GetString());
            using var signal = Process.Start(new ProcessStartInfo("kill")
            {
                ArgumentList = { "-TERM", process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) }
            })!;
            await signal.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, signal.ExitCode);
            await CheckResultAsync(process, 5, "interrupted", timeout.Token);
        }
        finally
        {
            StopIfRunning(process);
        }
    }

    private static Process Start(string? task)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            ArgumentList = { typeof(TaskRunCommand).Assembly.Location, "run", "--format", "json" },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (task is not null)
        {
            start.ArgumentList.Add(task);
        }

        return Process.Start(start)!;
    }

    private static async Task CheckResultAsync(Process process, int code, string reason, CancellationToken cancellationToken)
    {
        var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        Assert.Equal(code, process.ExitCode);
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines[..^1])
        {
            using var entry = JsonDocument.Parse(line);
            Assert.NotEqual("run_finished", entry.RootElement.GetProperty("type").GetString());
        }

        using var final = JsonDocument.Parse(lines[^1]);
        Assert.Equal("run_finished", final.RootElement.GetProperty("type").GetString());
        Assert.Equal(code, final.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Equal(reason, final.RootElement.GetProperty("reasonCode").GetString());
    }

    private static void StopIfRunning(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
            process.WaitForExit();
        }
    }
}
