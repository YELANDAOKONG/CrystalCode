using System.Text;

using CrystalCode.Engine.Formatting;
using CrystalCode.Engine.Tests.Plugins;
using CrystalCode.Engine.Tests.Tools;
using CrystalCode.Engine.Tools;
using CrystalCode.Plugins.Formatting;
using CrystalCode.Plugins.Formatting.Interfaces;

using Xunit;

namespace CrystalCode.Engine.Tests.Formatting;

public sealed class FileFormatterTests
{
    // Upper-cases the file in place, so a change is easy to see.
    private const string Upper = "tr a-z A-Z < \"$1\" > \"$1.tmp\" && mv \"$1.tmp\" \"$1\"";

    [Fact]
    public async Task Command_FormatsTheFileAndReportsTheChange()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.txt", "hello\n");
        var formatter = Create(root, Settings(Shell("upper", Upper, ".txt")));

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("HELLO\n", File.ReadAllText(path));
        Assert.True(outcome.Changed);
        Assert.Equal("upper", outcome.FormattedBy);
        Assert.Equal("Formatted with upper. Read the file again before editing it further.", outcome.ChangedNote);
    }

    [Fact]
    public async Task Command_UnchangedFileIsSuccessWithoutAChange()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.txt", "HELLO\n");
        var formatter = Create(root, Settings(Shell("upper", Upper, ".txt")));

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.False(outcome.Changed);
        Assert.Equal("upper", outcome.FormattedBy);
        Assert.Null(outcome.ChangedNote);
    }

    [Fact]
    public async Task Disabled_RunsNothing()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.txt", "hello\n");
        var formatter = Create(root, Settings(Shell("upper", Upper, ".txt")).WithEnabled(false));

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("hello\n", File.ReadAllText(path));
        Assert.Same(FormatOutcome.None, outcome);
    }

    [Fact]
    public async Task Extensions_AreComparedWithoutCaseAndOtherFilesAreSkipped()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var upper = Write(root, "a.TXT", "hello\n");
        var other = Write(root, "b.md", "hello\n");
        var none = Write(root, "Makefile", "hello\n");
        var formatter = Create(root, Settings(Shell("upper", Upper, ".txt")));

        await formatter.FormatAsync(upper, CancellationToken.None);
        await formatter.FormatAsync(other, CancellationToken.None);
        await formatter.FormatAsync(none, CancellationToken.None);

        Assert.Equal("HELLO\n", File.ReadAllText(upper));
        Assert.Equal("hello\n", File.ReadAllText(other));
        Assert.Equal("hello\n", File.ReadAllText(none));
    }

    [Fact]
    public async Task FailureFallsThroughToTheNextEntryAndRestoresTheFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.txt", "hello\n");
        var formatter = Create(
            root,
            Settings(
                Shell("broken", "echo partial > \"$1\"; exit 2", ".txt"),
                Shell("upper", Upper, ".txt")).WithReportFailures(true));

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("HELLO\n", File.ReadAllText(path));
        Assert.Equal("upper", outcome.FormattedBy);
        Assert.Equal(["Formatter broken exited with code 2."], outcome.Failures);
    }

    [Fact]
    public async Task FailureIsSilentUnlessReportingIsOn()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.txt", "hello\n");
        var formatter = Create(root, Settings(Shell("broken", "exit 2", ".txt")));

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Null(outcome.FormattedBy);
        Assert.Empty(outcome.Failures);
        var status = Assert.Single(formatter.Status());
        Assert.Equal("failed", status.State);
    }

    [Fact]
    public async Task MissingExecutableIsUnavailableAndIsNotTriedAgain()
    {
        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.txt", "hello\n");
        var entry = new FormatterEntry("ghost", ["/no/such/formatter", "$FILE"], null, [".txt"], null, null, true);
        var formatter = Create(root, Settings(entry).WithReportFailures(true));

        var first = await formatter.FormatAsync(path, CancellationToken.None);
        var second = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal(["Formatter ghost could not start."], first.Failures);
        Assert.Empty(second.Failures);
        Assert.Equal("unavailable", Assert.Single(formatter.Status()).State);
    }

    [Fact]
    public async Task Timeout_KillsTheCommandAndRestoresTheFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.txt", "hello\n");
        var entry = new FormatterEntry(
            "slow", ["/bin/sh", "-c", "echo changed > \"$1\"; sleep 30", "sh", "$FILE"], null, [".txt"], null, 1, true);
        var formatter = Create(root, Settings(entry).WithReportFailures(true));

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("hello\n", File.ReadAllText(path));
        Assert.Equal(["Formatter slow timed out after 1 second."], outcome.Failures);
        Assert.Equal("timed out", Assert.Single(formatter.Status()).State);
    }

    [Fact]
    public async Task Cancellation_PropagatesToTheCaller()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.txt", "hello\n");
        var formatter = Create(root, Settings(Shell("slow", "sleep 30", ".txt")));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await formatter.FormatAsync(path, cancel.Token));
        Assert.Equal("hello\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task Environment_ReachesTheCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.txt", "hello\n");
        var entry = new FormatterEntry(
            "env", ["/bin/sh", "-c", "printf '%s' \"$FORMAT_WORD\" > \"$1\"", "sh", "$FILE"], null, [".txt"],
            new Dictionary<string, string> { ["FORMAT_WORD"] = "from-env" }, null, true);
        var formatter = Create(root, Settings(entry));

        await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("from-env", File.ReadAllText(path));
    }

    [Fact]
    public async Task FilePlaceholder_IsReplacedInsideAnArgumentAndNothingIsSplit()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "with space.txt", "hello\n");
        var entry = new FormatterEntry(
            "sub", ["/bin/sh", "-c", "case \"$1\" in --file=*) printf done > \"${1#--file=}\";; esac", "sh", "--file=$FILE"],
            null, [".txt"], null, null, true);
        var formatter = Create(root, Settings(entry));

        await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("done", File.ReadAllText(path));
    }

    [Fact]
    public async Task LineEndings_PreserveRestoresTheOriginalStyleAndByteOrderMark()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Path.Combine(new Workspace(root.Path).Root, "a.txt");
        byte[] original = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("one\r\ntwo\r\n")];
        File.WriteAllBytes(path, original);
        // Drops the byte order mark and turns CRLF into LF.
        var strip = "LC_ALL=C tr -d '\\357\\273\\277\\r' < \"$1\" > \"$1.tmp\" && mv \"$1.tmp\" \"$1\"";
        var formatter = Create(root, Settings(Shell("strip", strip, ".txt")));

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("strip", outcome.FormattedBy);
        Assert.False(outcome.Changed);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task LineEndings_FormatterModeKeepsWhatTheFormatterWrote()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.txt", "one\r\ntwo\r\n");
        var strip = "tr -d '\\r' < \"$1\" > \"$1.tmp\" && mv \"$1.tmp\" \"$1\"";
        var formatter = Create(
            root, Settings(Shell("strip", strip, ".txt")).WithLineEndings(FormatterLineEndings.Formatter));

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.True(outcome.Changed);
        Assert.Equal("one\ntwo\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task Scope_WorkspaceSkipsFilesOutsideTheRootAndAllFormatsThem()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        using var outside = new TemporaryWorkspace();
        var path = Write(outside, "a.txt", "hello\n");
        var entry = Shell("upper", Upper, ".txt");

        await Create(root, Settings(entry).WithScope(FormatterScope.Workspace))
            .FormatAsync(path, CancellationToken.None);
        Assert.Equal("hello\n", File.ReadAllText(path));

        await Create(root, Settings(entry).WithScope(FormatterScope.All))
            .FormatAsync(path, CancellationToken.None);
        Assert.Equal("HELLO\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task BinaryAndNonUtf8FilesAreSkipped()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var binary = Path.Combine(new Workspace(root.Path).Root, "a.txt");
        File.WriteAllBytes(binary, [1, 0, 2]);
        var invalid = Path.Combine(new Workspace(root.Path).Root, "b.txt");
        File.WriteAllBytes(invalid, [0xC3, 0x28]);
        var formatter = Create(root, Settings(Shell("upper", Upper, ".txt")));

        Assert.Same(FormatOutcome.None, await formatter.FormatAsync(binary, CancellationToken.None));
        Assert.Same(FormatOutcome.None, await formatter.FormatAsync(invalid, CancellationToken.None));
        Assert.Equal([1, 0, 2], File.ReadAllBytes(binary));
        Assert.Equal([0xC3, 0x28], File.ReadAllBytes(invalid));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Plugin_FormatsTextAndKeepsLineEndingsAndByteOrderMark(bool hasByteOrderMark)
    {
        using var root = new TemporaryWorkspace();
        var path = Path.Combine(new Workspace(root.Path).Root, "a.cs");
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasByteOrderMark);
        File.WriteAllText(path, "a\r\nb\r\n", encoding);
        var plugin = new Plugin("roslyn", [".CS"], request =>
        {
            Assert.Equal("a.cs", request.Path);
            Assert.True(request.InWorkspace);
            Assert.Equal("a\r\nb\r\n", request.Text);
            return Task.FromResult<string?>(request.Text.Replace("\r\n", "\n").ToUpperInvariant());
        });
        var formatter = Create(root, Settings(PluginEntry("roslyn")), plugin);

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes("A\r\nB\r\n")], File.ReadAllBytes(path));
        Assert.True(outcome.Changed);
        Assert.Equal("roslyn", outcome.FormattedBy);
    }

    [Fact]
    public async Task Plugin_ReceivesAnAbsolutePathOutsideTheWorkspace()
    {
        using var root = new TemporaryWorkspace();
        using var outside = new TemporaryWorkspace();
        var path = Write(outside, "a.cs", "a\n");
        PluginFormatRequest? seen = null;
        var plugin = new Plugin("roslyn", [".cs"], request =>
        {
            seen = request;
            return Task.FromResult<string?>(null);
        });
        var formatter = Create(root, Settings(PluginEntry("roslyn")), plugin);

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.False(seen!.InWorkspace);
        Assert.Equal(path, seen.Path);
        Assert.False(outcome.Changed);
        Assert.Equal("roslyn", outcome.FormattedBy);
    }

    [Fact]
    public async Task Plugin_WithoutAnEntryNeverRuns()
    {
        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.cs", "a\n");
        var calls = 0;
        var plugin = new Plugin("roslyn", [".cs"], _ =>
        {
            calls++;
            return Task.FromResult<string?>("changed");
        });
        var other = new FormatterEntry("fmt", ["/bin/true", "$FILE"], null, [".other"], null, null, true);
        var formatter = Create(root, Settings(other), plugin);

        await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal(0, calls);
        Assert.Equal("a\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task Plugin_EntryNamingAMissingPluginIsUnavailable()
    {
        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.cs", "a\n");
        var formatter = Create(root, Settings(PluginEntry("roslyn")));

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Null(outcome.FormattedBy);
        Assert.Equal("unavailable", Assert.Single(formatter.Status()).State);
    }

    [Fact]
    public async Task Plugin_ExceptionDisablesTheFormatterWithoutLeakingItsText()
    {
        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.cs", "secret source\n");
        var notes = new List<string>();
        var plugin = new Plugin("roslyn", [".cs"], _ => throw new InvalidOperationException("secret source"));
        var formatter = Create(root, Settings(PluginEntry("roslyn")).WithReportFailures(true), plugin, notes);

        var first = await formatter.FormatAsync(path, CancellationToken.None);
        var second = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal(["Formatter roslyn failed."], first.Failures);
        Assert.Empty(second.Failures);
        Assert.Equal(1, plugin.Calls);
        var note = Assert.Single(notes);
        Assert.Contains("'plugin-dir'", note, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", note, StringComparison.Ordinal);
        Assert.Equal("unavailable", Assert.Single(formatter.Status()).State);
    }

    [Fact]
    public async Task Plugin_InvalidTextDisablesTheFormatter()
    {
        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.cs", "a\n");
        var plugin = new Plugin("roslyn", [".cs"], _ => Task.FromResult<string?>("bad \ud800 text"));
        var formatter = Create(root, Settings(PluginEntry("roslyn")), plugin);

        await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("a\n", File.ReadAllText(path));
        Assert.Equal("unavailable", Assert.Single(formatter.Status()).State);
    }

    [Fact]
    public async Task Plugin_OversizeResultIsRefused()
    {
        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.cs", "a\n");
        var plugin = new Plugin("roslyn", [".cs"],
            _ => Task.FromResult<string?>(new string('a', WorkspaceLimits.MaximumWriteBytes + 1)));
        var formatter = Create(root, Settings(PluginEntry("roslyn")), plugin);

        await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("a\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task Plugin_FileChangedDuringFormattingIsLeftAlone()
    {
        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.cs", "a\n");
        var plugin = new Plugin("roslyn", [".cs"], _ =>
        {
            File.WriteAllText(path, "someone else\n");
            return Task.FromResult<string?>("A\n");
        });
        var formatter = Create(root, Settings(PluginEntry("roslyn")).WithReportFailures(true), plugin);

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("someone else\n", File.ReadAllText(path));
        Assert.Equal(["Formatter roslyn was skipped because the file changed."], outcome.Failures);
    }

    [Fact]
    public async Task Plugin_TimeoutDisablesItAndKeepsThePermitUntilTheWorkExits()
    {
        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.cs", "a\n");
        using var release = new ManualResetEventSlim();
        using var entered = new SemaphoreSlim(0, 1);
        var time = new SyntaxTestTimeProvider();
        var plugin = new Plugin("roslyn", [".cs"], _ =>
        {
            entered.Release();
            release.Wait();
            return Task.FromResult<string?>(null);
        });
        var formatter = Create(root, Settings(PluginEntry("roslyn")).WithReportFailures(true), plugin, timeProvider: time);

        var pending = formatter.FormatAsync(path, CancellationToken.None).AsTask();
        Assert.True(await entered.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.FromSeconds(10), time.DueTime);
        time.Expire();
        var outcome = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        release.Set();

        Assert.Equal(["Formatter roslyn timed out after 10 seconds."], outcome.Failures);
        Assert.Equal("unavailable", Assert.Single(formatter.Status()).State);
    }

    [Fact]
    public async Task Plugin_FailureFallsThroughToACommandEntry()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.cs", "a\n");
        var plugin = new Plugin("roslyn", [".cs"], _ => throw new InvalidOperationException());
        var formatter = Create(root, Settings(PluginEntry("roslyn"), Shell("upper", Upper, ".cs")), plugin);

        var outcome = await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("upper", outcome.FormattedBy);
        Assert.Equal("A\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task DisabledEntryIsSkipped()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var path = Write(root, "a.txt", "hello\n");
        var formatter = Create(root, Settings(Shell("upper", Upper, ".txt").WithEnabled(false)));

        await formatter.FormatAsync(path, CancellationToken.None);

        Assert.Equal("hello\n", File.ReadAllText(path));
        Assert.Equal("disabled", Assert.Single(formatter.Status()).State);
    }

    private static FileFormatter Create(
        TemporaryWorkspace root,
        FormatterSettings settings,
        Plugin? plugin = null,
        List<string>? notes = null,
        TimeProvider? timeProvider = null)
    {
        var formatter = new FileFormatter(
            new Workspace(root.Path), () => settings, text => notes?.Add(text), timeProvider);
        if (plugin is not null)
        {
            formatter.UsePlugins(new PluginFormatterSet(
                [new PluginFormatterRegistration("plugin-dir", plugin.Name, plugin, plugin.Extensions)]));
        }

        return formatter;
    }

    private static FormatterSettings Settings(params FormatterEntry[] entries) =>
        new(true, FormatterScope.All, FormatterLineEndings.Preserve, false, entries);

    private static FormatterEntry Shell(string name, string script, string extension) =>
        new(name, ["/bin/sh", "-c", script, "sh", "$FILE"], null, [extension], null, null, true);

    private static FormatterEntry PluginEntry(string name) =>
        new(name, null, name, null, null, null, true);

    private static string Write(TemporaryWorkspace root, string name, string text)
    {
        // Tools hand the formatter canonical paths, so tests do too.
        var path = Path.Combine(new Workspace(root.Path).Root, name);
        File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(text));
        return path;
    }

    private sealed class Plugin(string name, string[] extensions, Func<PluginFormatRequest, Task<string?>> format)
        : IPluginFormatter
    {
        public int Calls { get; private set; }

        public string Name { get; } = name;

        public IReadOnlyList<string> Extensions { get; } = extensions.Select(static value => value.ToLowerInvariant()).ToArray();

        public Task<string?> FormatAsync(PluginFormatRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return format(request);
        }
    }
}
