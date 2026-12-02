using System.Text.Json;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Formatting;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Tests.Home;

using Xunit;

namespace CrystalCode.Engine.Tests.Formatting;

public sealed class FormatterSettingsTests
{
    [Fact]
    public void Store_DefaultsToOff()
    {
        using var root = new TemporaryHome();
        var store = new DiskSettingsStore(root.Home);
        store.LoadOrCreate();

        Assert.Equal(FormatterSettings.Off, store.Load().Formatter);
        Assert.False(store.Load().Formatter.Enabled);
    }

    [Fact]
    public void Store_ReadsEntriesInFileOrderAndRoundTrips()
    {
        using var root = new TemporaryHome();
        var store = new DiskSettingsStore(root.Home);
        store.LoadOrCreate();
        WriteConfig(root, """
            {
              "enabled": true, "scope": "workspace", "lineEndings": "formatter", "reportFailures": true,
              "entries": {
                "zeta": { "command": ["fmt", "--write", "$FILE"], "extensions": [".TS", ".json"],
                          "environment": { "A": "1" }, "timeoutSeconds": 5 },
                "alpha": { "plugin": "roslyn", "timeoutSeconds": 20 },
                "off": { "enabled": false, "command": ["x", "--file=$FILE"], "extensions": [".md"] }
              }
            }
            """);

        var loaded = store.Load().Formatter;

        Assert.True(loaded.Enabled);
        Assert.Equal(FormatterScope.Workspace, loaded.Scope);
        Assert.Equal(FormatterLineEndings.Formatter, loaded.LineEndings);
        Assert.True(loaded.ReportFailures);
        Assert.Equal(["zeta", "alpha", "off"], loaded.Entries.Select(entry => entry.Name));
        Assert.Equal([".ts", ".json"], loaded.Entries[0].Extensions);
        Assert.Equal("1", loaded.Entries[0].Environment["A"]);
        Assert.Equal(5, loaded.Entries[0].TimeoutSeconds);
        Assert.Equal("roslyn", loaded.Entries[1].Plugin);
        Assert.Equal(20, loaded.Entries[1].TimeoutSeconds);
        Assert.False(loaded.Entries[2].Enabled);

        store.Save(store.Load());
        var reloaded = store.Load().Formatter;
        Assert.Equal(loaded.Entries.Select(entry => entry.Name), reloaded.Entries.Select(entry => entry.Name));
        Assert.Equal(loaded.Scope, reloaded.Scope);
        Assert.Equal(loaded.LineEndings, reloaded.LineEndings);
        Assert.Equal(loaded.ReportFailures, reloaded.ReportFailures);
        Assert.False(reloaded.Entries[2].Enabled);
        Assert.Equal(20, reloaded.Entries[1].TimeoutSeconds);
    }

    [Fact]
    public void Store_OmitsTheObjectWhileEverythingIsDefault()
    {
        using var root = new TemporaryHome();
        var store = new DiskSettingsStore(root.Home);
        store.LoadOrCreate();
        store.Save(store.Load());

        using var saved = JsonDocument.Parse(File.ReadAllText(root.Home.ConfigPath));
        Assert.False(saved.RootElement.TryGetProperty("formatter", out _));
    }

    [Fact]
    public void Store_KeepsEntriesWhileTheMasterSwitchIsOff()
    {
        using var root = new TemporaryHome();
        var store = new DiskSettingsStore(root.Home);
        store.LoadOrCreate();
        WriteConfig(root, """{ "entries": { "a": { "command": ["f", "$FILE"], "extensions": [".x"] } } }""");

        var loaded = store.Load().Formatter;

        Assert.False(loaded.Enabled);
        Assert.Single(loaded.Entries);
    }

    [Theory]
    [InlineData("""{ "scope": "nearby" }""", "formatter.scope must be workspace or all.")]
    [InlineData("""{ "lineEndings": "crlf" }""", "formatter.lineEndings must be preserve or formatter.")]
    [InlineData("""{ "entries": [] }""", "formatter.entries must be an object.")]
    [InlineData("""{ "entries": { "a": { "extensions": [".x"] } } }""", "formatter.entries: Formatter 'a' must set exactly one of command and plugin.")]
    [InlineData("""{ "entries": { "a": { "command": ["f", "$FILE"], "plugin": "p", "extensions": [".x"] } } }""", "formatter.entries: Formatter 'a' must set exactly one of command and plugin.")]
    [InlineData("""{ "entries": { "a": { "command": ["f", "x"], "extensions": [".x"] } } }""", "formatter.entries: Formatter 'a' command must contain $FILE in at least one argument.")]
    [InlineData("""{ "entries": { "a": { "command": ["f", ""], "extensions": [".x"] } } }""", "formatter.entries: Formatter 'a' command entries cannot be empty.")]
    [InlineData("""{ "entries": { "a": { "command": ["f", "$FILE"] } } }""", "formatter.entries: Formatter 'a' needs extensions that start with a dot, such as \".ts\".")]
    [InlineData("""{ "entries": { "a": { "command": ["f", "$FILE"], "extensions": ["ts"] } } }""", "formatter.entries: Formatter 'a' needs extensions that start with a dot, such as \".ts\".")]
    [InlineData("""{ "entries": { "a": { "plugin": "p", "extensions": [".x"] } } }""", "formatter.entries: Formatter 'a' takes its extensions from the plugin.")]
    [InlineData("""{ "entries": { "a": { "plugin": "p", "environment": { "A": "1" } } } }""", "formatter.entries: Formatter 'a' environment applies to command formatters only.")]
    [InlineData("""{ "entries": { "a": { "command": ["f", "$FILE"], "extensions": [".x"], "timeoutSeconds": 601 } } }""", "formatter.entries: Formatter 'a' timeout must be between 1 and 600 seconds.")]
    [InlineData("""{ "entries": { "a": { "plugin": "p", "timeoutSeconds": 0 } } }""", "formatter.entries: Formatter 'a' timeout must be between 1 and 120 seconds.")]
    [InlineData("""{ "entries": { "bad name": { "plugin": "p" } } }""", "formatter.entries: Formatter names must be 1 to 64 letters, digits, hyphens, underscores, or dots.")]
    [InlineData("""{ "entries": { "a": { "plugin": "p" }, "A": { "plugin": "q" } } }""", "formatter.entries: Formatter 'A' is listed more than once.")]
    public void Store_RejectsInvalidValues(string formatter, string message)
    {
        using var root = new TemporaryHome();
        var store = new DiskSettingsStore(root.Home);
        store.LoadOrCreate();
        WriteConfig(root, formatter);

        var error = Assert.Throws<InvalidOperationException>(store.Load);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void WithEntryEnabled_SwitchesOneEntryWithoutCase()
    {
        var settings = new FormatterSettings(true, FormatterScope.All, FormatterLineEndings.Preserve, false,
        [
            new FormatterEntry("a", ["f", "$FILE"], null, [".x"], null, null, true),
            new FormatterEntry("b", null, "p", null, null, null, true)
        ]);

        var changed = settings.WithEntryEnabled("B", false);

        Assert.NotNull(changed);
        Assert.True(changed.Entries[0].Enabled);
        Assert.False(changed.Entries[1].Enabled);
        Assert.Null(settings.WithEntryEnabled("missing", true));
    }

    [Fact]
    public void Entry_SubstitutesNothingAndKeepsDefaultTimeouts()
    {
        var command = new FormatterEntry("a", ["f", "--in=$FILE"], null, [".X"], null, null, true);
        var plugin = new FormatterEntry("b", null, "p", null, null, null, true);

        Assert.Equal(FormatterEntry.DefaultCommandTimeoutSeconds, command.TimeoutSeconds);
        Assert.Equal(FormatterEntry.DefaultPluginTimeoutSeconds, plugin.TimeoutSeconds);
        Assert.Equal([".x"], command.Extensions);
        Assert.True(command.HasDefaultTimeout);
        Assert.True(plugin.HasDefaultTimeout);
    }

    private static void WriteConfig(TemporaryHome root, string formatter) =>
        File.WriteAllText(
            root.Home.ConfigPath,
            "{ \"provider\": \"ollama\", \"model\": \"qwen3:8b\", \"formatter\": " + formatter + " }");
}
