using System.ComponentModel;
using System.Diagnostics;
using System.Text;

using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Shell;
using CrystalCode.Plugins.Formatting;

namespace CrystalCode.Engine.Formatting;

/// <summary>
/// Formats a file after a file tool wrote it, using the entries the operator
/// configured. The first enabled entry that matches the extension and
/// succeeds ends the search. A failing entry leaves the file as the tool
/// wrote it and the next matching entry is tried.
/// </summary>
internal sealed class FileFormatter
{
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly Workspace _workspace;
    private readonly Func<FormatterSettings> _settings;
    private readonly Action<string> _note;
    private readonly TimeProvider _timeProvider;
    // Held until plugin work really exits, so reloads cannot pile up running calls.
    private readonly SemaphoreSlim _limiter = new(2, 2);
    private readonly CancellationTokenSource _retirement = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, FormatterResult> _results = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unavailable = new(StringComparer.OrdinalIgnoreCase);
    private PluginFormatterSet _plugins = PluginFormatterSet.Empty;
    private FormatterSettings? _seen;

    public FileFormatter(
        Workspace workspace,
        Func<FormatterSettings> settings,
        Action<string> note,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(note);
        _workspace = workspace;
        _settings = settings;
        _note = note;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Replaces the plugin formatters after plugins load or reload.</summary>
    public void UsePlugins(PluginFormatterSet plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        lock (_gate)
        {
            _plugins = plugins;
        }
    }

    /// <summary>Cancels waiting and running formatters when the session closes.</summary>
    public void Retire()
    {
        if (!_retirement.IsCancellationRequested)
        {
            _retirement.Cancel();
        }
    }

    public IReadOnlyList<FormatterEntryStatus> Status()
    {
        var settings = _settings();
        PluginFormatterSet plugins;
        lock (_gate)
        {
            plugins = _plugins;
        }

        var result = new List<FormatterEntryStatus>(settings.Entries.Count);
        foreach (var entry in settings.Entries)
        {
            var registration = entry.IsCommand ? null : plugins.Find(entry.Plugin!);
            var extensions = entry.IsCommand ? entry.Extensions : registration?.Extensions ?? [];
            string state;
            lock (_gate)
            {
                state = !entry.Enabled
                    ? "disabled"
                    : (!entry.IsCommand && registration is null) || _unavailable.Contains(entry.Name)
                        ? "unavailable"
                        : _results.GetValueOrDefault(entry.Name) switch
                        {
                            FormatterResult.Succeeded => "ok",
                            FormatterResult.Failed => "failed",
                            FormatterResult.TimedOut => "timed out",
                            FormatterResult.Unavailable => "unavailable",
                            _ => "not run"
                        };
            }

            result.Add(new FormatterEntryStatus(entry.Name, entry.IsCommand ? "command" : "plugin", extensions, state));
        }

        return result;
    }

    public async ValueTask<FormatOutcome> FormatAsync(string fullPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        var settings = _settings();
        if (!settings.Enabled || settings.Entries.Count == 0)
        {
            return FormatOutcome.None;
        }

        Refresh(settings);
        var inWorkspace = _workspace.Contains(fullPath);
        if (settings.Scope == FormatterScope.Workspace && !inWorkspace)
        {
            return FormatOutcome.None;
        }

        var extension = Path.GetExtension(fullPath).ToLowerInvariant();
        if (extension.Length == 0 || !TryReadOriginal(fullPath, out var original))
        {
            return FormatOutcome.None;
        }

        PluginFormatterSet plugins;
        lock (_gate)
        {
            plugins = _plugins;
        }

        var failures = new List<string>();
        foreach (var entry in settings.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!entry.Enabled)
            {
                continue;
            }

            PluginFormatterRegistration? registration = null;
            if (entry.IsCommand)
            {
                bool unavailable;
                lock (_gate)
                {
                    unavailable = _unavailable.Contains(entry.Name);
                }

                if (unavailable || !entry.Extensions.Contains(extension))
                {
                    continue;
                }
            }
            else
            {
                registration = plugins.Find(entry.Plugin!);
                if (registration is null)
                {
                    Record(entry, FormatterResult.Unavailable);
                    continue;
                }

                if (!registration.Extensions.Contains(extension))
                {
                    continue;
                }
            }

            var failure = entry.IsCommand
                ? await RunCommandAsync(entry, fullPath, original, settings, cancellationToken)
                : await RunPluginAsync(entry, registration!, plugins, fullPath, inWorkspace, original, settings, cancellationToken);
            if (failure is null)
            {
                return new FormatOutcome(entry.Name, ChangedSince(fullPath, original), failures);
            }

            if (settings.ReportFailures)
            {
                failures.Add(failure);
            }
        }

        return new FormatOutcome(null, false, failures);
    }

    private void Refresh(FormatterSettings settings)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_seen, settings))
            {
                // A settings change may fix a command path, so look again.
                _unavailable.Clear();
                _seen = settings;
            }
        }
    }

    private void Record(FormatterEntry entry, FormatterResult result)
    {
        lock (_gate)
        {
            _results[entry.Name] = result;
        }
    }

    private static bool TryReadOriginal(string fullPath, out OriginalFile original)
    {
        original = null!;
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists || info.Length > WorkspaceLimits.MaximumWriteBytes)
            {
                return false;
            }

            var bytes = File.ReadAllBytes(fullPath);
            if (bytes.AsSpan().Contains((byte)0))
            {
                return false;
            }

            var bom = bytes.AsSpan().StartsWith(StrictUtf8.Preamble);
            var text = StrictUtf8.GetString(bytes.AsSpan(bom ? StrictUtf8.Preamble.Length : 0));
            original = new OriginalFile(bytes, bom, text, LineEndingText.IsCrLf(text));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool ChangedSince(string fullPath, OriginalFile original)
    {
        try
        {
            return !File.ReadAllBytes(fullPath).AsSpan().SequenceEqual(original.Bytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<string?> RunCommandAsync(
        FormatterEntry entry,
        string fullPath,
        OriginalFile original,
        FormatterSettings settings,
        CancellationToken cancellationToken)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = Substitute(entry.Command[0], fullPath),
            WorkingDirectory = _workspace.Root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        for (var index = 1; index < entry.Command.Count; index++)
        {
            process.StartInfo.ArgumentList.Add(Substitute(entry.Command[index], fullPath));
        }

        foreach (var (name, value) in entry.Environment)
        {
            process.StartInfo.Environment[name] = value;
        }

        try
        {
            if (!process.Start())
            {
                return Unavailable(entry);
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return Unavailable(entry);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _retirement.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(entry.TimeoutSeconds));
        var output = ProcessOutputReader.ReadStreamsAsync(process, timeout.Token);
        try
        {
            // An interactive formatter gets end of input instead of waiting on the terminal.
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            await output;
            if (process.ExitCode != 0)
            {
                Restore(fullPath, original);
                Record(entry, FormatterResult.Failed);
                return $"Formatter {entry.Name} exited with code {process.ExitCode}.";
            }
        }
        catch (OperationCanceledException)
        {
            Restore(fullPath, original);
            cancellationToken.ThrowIfCancellationRequested();
            if (_retirement.IsCancellationRequested)
            {
                Record(entry, FormatterResult.Failed);
                return $"Formatter {entry.Name} was stopped.";
            }

            Record(entry, FormatterResult.TimedOut);
            return $"Formatter {entry.Name} timed out after {entry.TimeoutSeconds} {(entry.TimeoutSeconds == 1 ? "second" : "seconds")}.";
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            Restore(fullPath, original);
            Record(entry, FormatterResult.Failed);
            return $"Formatter {entry.Name} failed.";
        }
        finally
        {
            BashProcess.TryKill(process);
            try
            {
                await output;
            }
            catch (Exception)
            {
                // Output is discarded, so a read that was cut off has nothing to report.
            }
        }

        if (!TryNormalize(fullPath, original, settings.LineEndings))
        {
            Restore(fullPath, original);
            Record(entry, FormatterResult.Failed);
            return $"Formatter {entry.Name} failed.";
        }

        Record(entry, FormatterResult.Succeeded);
        return null;
    }

    private async Task<string?> RunPluginAsync(
        FormatterEntry entry,
        PluginFormatterRegistration registration,
        PluginFormatterSet plugins,
        string fullPath,
        bool inWorkspace,
        OriginalFile original,
        FormatterSettings settings,
        CancellationToken cancellationToken)
    {
        if (!_limiter.Wait(0))
        {
            Record(entry, FormatterResult.Failed);
            return $"Formatter {entry.Name} is busy.";
        }

        var request = new PluginFormatRequest(
            inWorkspace ? _workspace.ToRelative(fullPath) : fullPath,
            inWorkspace,
            original.Text);
        var invocation = new CancellationTokenSource();
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _retirement.Token);
        // Entry and the returned task both run on a worker: either may block or throw.
        var work = Task.Run(async () =>
        {
            try
            {
                invocation.Token.ThrowIfCancellationRequested();
                return await registration.Formatter.FormatAsync(request, invocation.Token);
            }
            finally
            {
                _limiter.Release();
            }
        });
        string? formatted;
        try
        {
            formatted = await work.WaitAsync(TimeSpan.FromSeconds(entry.TimeoutSeconds), _timeProvider, waiting.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (_retirement.IsCancellationRequested)
        {
            Record(entry, FormatterResult.Failed);
            return $"Formatter {entry.Name} was stopped.";
        }
        catch (TimeoutException)
        {
            Disable(entry, registration, plugins);
            Record(entry, FormatterResult.TimedOut);
            return $"Formatter {entry.Name} timed out after {entry.TimeoutSeconds} {(entry.TimeoutSeconds == 1 ? "second" : "seconds")}.";
        }
        catch (Exception)
        {
            Disable(entry, registration, plugins);
            Record(entry, FormatterResult.Failed);
            return $"Formatter {entry.Name} failed.";
        }
        finally
        {
            _ = CleanupAsync(work, invocation);
        }

        if (formatted is null)
        {
            Record(entry, FormatterResult.Succeeded);
            return null;
        }

        var text = settings.LineEndings == FormatterLineEndings.Preserve && original.CrLf is bool crlf
            ? LineEndingText.Apply(formatted, crlf)
            : formatted;
        byte[] bytes;
        try
        {
            bytes = Encode(text, original.HasByteOrderMark);
        }
        catch (EncoderFallbackException)
        {
            Disable(entry, registration, plugins);
            Record(entry, FormatterResult.Failed);
            return $"Formatter {entry.Name} failed.";
        }

        if (bytes.Length > WorkspaceLimits.MaximumWriteBytes)
        {
            Disable(entry, registration, plugins);
            Record(entry, FormatterResult.Failed);
            return $"Formatter {entry.Name} failed.";
        }

        try
        {
            if (!File.ReadAllBytes(fullPath).AsSpan().SequenceEqual(original.Bytes))
            {
                Record(entry, FormatterResult.Failed);
                return $"Formatter {entry.Name} was skipped because the file changed.";
            }

            if (!bytes.AsSpan().SequenceEqual(original.Bytes))
            {
                File.WriteAllBytes(fullPath, bytes);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Record(entry, FormatterResult.Failed);
            return $"Formatter {entry.Name} failed.";
        }

        Record(entry, FormatterResult.Succeeded);
        return null;
    }

    private void Disable(FormatterEntry entry, PluginFormatterRegistration registration, PluginFormatterSet plugins)
    {
        if (plugins.Disable(registration) && !_retirement.IsCancellationRequested)
        {
            _note($"Plugin '{registration.DirectoryName}' formatter '{entry.Plugin}' was disabled until reload because it failed, returned invalid text, or exceeded its time limit.");
        }
    }

    private string? Unavailable(FormatterEntry entry)
    {
        lock (_gate)
        {
            _unavailable.Add(entry.Name);
            _results[entry.Name] = FormatterResult.Unavailable;
        }

        return $"Formatter {entry.Name} could not start.";
    }

    private static string Substitute(string argument, string fullPath) =>
        argument.Replace(FormatterEntry.FilePlaceholder, fullPath, StringComparison.Ordinal);

    private static byte[] Encode(string text, bool byteOrderMark)
    {
        var body = StrictUtf8.GetBytes(text);
        if (!byteOrderMark)
        {
            return body;
        }

        var bytes = new byte[StrictUtf8.Preamble.Length + body.Length];
        StrictUtf8.Preamble.CopyTo(bytes);
        body.CopyTo(bytes.AsSpan(StrictUtf8.Preamble.Length));
        return bytes;
    }

    /// <summary>
    /// Puts the byte order mark and line endings back the way the file had
    /// them, when the policy asks. A file the formatter left as invalid UTF-8
    /// is a failure, because later tools read it as text.
    /// </summary>
    private static bool TryNormalize(string fullPath, OriginalFile original, FormatterLineEndings lineEndings)
    {
        try
        {
            var current = File.ReadAllBytes(fullPath);
            var bom = current.AsSpan().StartsWith(StrictUtf8.Preamble);
            var text = StrictUtf8.GetString(current.AsSpan(bom ? StrictUtf8.Preamble.Length : 0));
            if (lineEndings == FormatterLineEndings.Preserve && original.CrLf is bool crlf)
            {
                text = LineEndingText.Apply(text, crlf);
            }

            var bytes = Encode(text, original.HasByteOrderMark);
            if (!bytes.AsSpan().SequenceEqual(current))
            {
                File.WriteAllBytes(fullPath, bytes);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return false;
        }
    }

    private static void Restore(string fullPath, OriginalFile original)
    {
        try
        {
            if (!File.Exists(fullPath) || !File.ReadAllBytes(fullPath).AsSpan().SequenceEqual(original.Bytes))
            {
                File.WriteAllBytes(fullPath, original.Bytes);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The file stays as the formatter left it; the failure is already reported.
        }
    }

    private static async Task CleanupAsync(Task work, CancellationTokenSource invocation)
    {
        try
        {
            await invocation.CancelAsync();
        }
        catch (Exception)
        {
            // Plugin cancellation callbacks may throw; their text is never diagnostic output.
        }

        try
        {
            await work;
        }
        catch (Exception)
        {
            // The caller already handled the outcome that mattered.
        }

        invocation.Dispose();
    }

    private sealed record OriginalFile(byte[] Bytes, bool HasByteOrderMark, string Text, bool? CrLf);
}
