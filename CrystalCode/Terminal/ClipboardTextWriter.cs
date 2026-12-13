using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace CrystalCode.Terminal;

/// <summary>Pass message bytes to a local clipboard helper through stdin only.</summary>
internal static class ClipboardTextWriter
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);

    internal static async Task<bool> WriteAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = Encoding.UTF8.GetBytes(text);
        foreach (var command in Commands())
        {
            if (await TryWriteAsync(command, bytes, cancellationToken))
            {
                return true;
            }
        }
        return false;
    }

    private static IEnumerable<ProcessStartInfo> Commands()
    {
        if (OperatingSystem.IsMacOS())
        {
            var command = new ProcessStartInfo("/usr/bin/pbcopy");
            command.Environment["LC_ALL"] = "en_US.UTF-8";
            yield return command;
        }
        else if (OperatingSystem.IsWindows())
        {
            const string script = """
                $ErrorActionPreference = 'Stop'
                Add-Type -AssemblyName System.Windows.Forms
                $reader = [IO.StreamReader]::new([Console]::OpenStandardInput(), [Text.Encoding]::UTF8, $false)
                [Windows.Forms.Clipboard]::SetText($reader.ReadToEnd())
                """;
            var executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            yield return new ProcessStartInfo(executable)
            {
                ArgumentList = { "-NoProfile", "-NonInteractive", "-STA", "-Command", script }
            };
        }
        else if (OperatingSystem.IsLinux())
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            {
                yield return new ProcessStartInfo("wl-copy") { ArgumentList = { "--type", "text/plain;charset=utf-8" } };
            }
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            {
                yield return new ProcessStartInfo("xclip") { ArgumentList = { "-selection", "clipboard", "-in" } };
                yield return new ProcessStartInfo("xsel") { ArgumentList = { "--clipboard", "--input" } };
            }
        }
    }

    internal static async Task<bool> TryWriteAsync(ProcessStartInfo command, byte[] bytes, CancellationToken cancellationToken)
    {
        command.UseShellExecute = false;
        command.CreateNoWindow = true;
        command.RedirectStandardInput = true;
        command.RedirectStandardOutput = true;
        command.RedirectStandardError = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        using var process = new Process { StartInfo = command };
        try
        {
            if (!process.Start())
            {
                return false;
            }
            await using (var input = process.StandardInput.BaseStream)
            {
                await input.WriteAsync(bytes, timeout.Token);
            }
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0;
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException
            or OperationCanceledException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
            catch (Exception cleanup) when (cleanup is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // The helper may have exited or failed to start.
            }
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }
}
