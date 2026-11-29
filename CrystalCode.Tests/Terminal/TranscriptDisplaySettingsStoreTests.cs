using CrystalCode.Display.Transcript;
using CrystalCode.Terminal;

using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class TranscriptDisplaySettingsStoreTests
{
    [Fact]
    public void SaveAndLoad_UsesTerminalOnlyJsonAndPreservesPreferences()
    {
        using var directory = new TemporaryDirectory();
        var store = new TranscriptDisplaySettingsStore(directory.Root);
        var settings = new TranscriptDisplaySettings(
            ToolCalls: AutoFoldMode.KeepLatest,
            Thinking: AutoFoldMode.CollapseWhenDone,
            Process: AutoFoldMode.Off,
            ReopenOnNewReply: true);

        store.Save(settings);

        Assert.Equal(settings, store.Load());
        Assert.True(File.Exists(Path.Combine(directory.Root, "terminal.json")));
        Assert.False(File.Exists(Path.Combine(directory.Root, "config.json")));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("crystal-terminal-settings-").FullName;

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
