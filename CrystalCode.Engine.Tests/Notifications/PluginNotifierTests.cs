using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Notifications;
using CrystalCode.Engine.Tests.Home;
using CrystalCode.Plugins.Notifications;
using CrystalCode.Plugins.Notifications.Interfaces;

using Xunit;

namespace CrystalCode.Engine.Tests.Notifications;

public sealed class PluginNotifierTests
{
    [Fact]
    public void Admission_AdmitsValidAndRejectsInvalidAndDuplicateNames()
    {
        var registrations = new List<PluginNotifierRegistration>();
        var notes = new List<string>();

        PluginNotifierAdmission.Add("one", [new Fake("desk"), new Fake("bad name")], registrations, notes);
        PluginNotifierAdmission.Add("two", [new Fake("DESK")], registrations, notes);

        Assert.Equal("one", Assert.Single(registrations).DirectoryName);
        Assert.Equal(
            [
                "Plugin 'one' omitted a notifier with an invalid name.",
                "Plugin 'two' omitted duplicate notifier 'DESK'."
            ],
            notes);
    }

    [Fact]
    public async Task Test_DeliversASanitizedNoticeToTheNamedNotifier()
    {
        var fake = new Fake("desk");
        var notifier = Create(Settings("desk"), fake, out _);

        var failure = await notifier.TestAsync(CancellationToken.None);

        Assert.Null(failure);
        var notice = Assert.Single(fake.Notices);
        Assert.Equal("test", notice.EventName);
        Assert.Equal("Test notification.", notice.Text);
        Assert.Equal("/work", notice.Workspace);
        Assert.Equal("session-1", notice.Session);
    }

    [Fact]
    public async Task Begin_DeliversOnlySubscribedEventsWithCleanFields()
    {
        var fake = new Fake("desk");
        var notifier = Create(Settings("desk"), fake, out _);

        using (notifier.Begin(new OperatorNotice(
            OperatorNotifyEvent.Approval,
            "Approval needed:\nrun it",
            [new("TOOL", "bash")])))
        {
            await WaitAsync(() => fake.Notices.Count > 0);
        }

        using (notifier.Begin(new OperatorNotice(OperatorNotifyEvent.Turn, "done", [])))
        {
            await Task.Delay(200);
        }

        var notice = Assert.Single(fake.Notices);
        Assert.Equal("approval", notice.EventName);
        Assert.Equal("Approval needed: run it", notice.Text);
        Assert.Equal("bash", notice.Fields["TOOL"]);
    }

    [Fact]
    public async Task Test_ReportsAMissingNotifier()
    {
        var notifier = Create(Settings("absent"), new Fake("desk"), out _);

        var failure = await notifier.TestAsync(CancellationToken.None);

        Assert.Equal("The plugin notifier 'absent' is missing or was disabled.", failure);
    }

    [Fact]
    public async Task Test_AThrowingNotifierIsDisabledWithoutItsExceptionText()
    {
        var fake = new Fake("desk") { Throw = true };
        var notifier = Create(Settings("desk"), fake, out _);

        var first = await notifier.TestAsync(CancellationToken.None);
        var second = await notifier.TestAsync(CancellationToken.None);

        Assert.Equal(
            "The plugin notifier 'desk' in plugin 'one' failed and is disabled until reload.",
            first);
        Assert.DoesNotContain("secret", first, StringComparison.Ordinal);
        Assert.Equal("The plugin notifier 'desk' is missing or was disabled.", second);
        Assert.Single(fake.Notices);
    }

    [Fact]
    public async Task Test_ANotifierThatExceedsTheTimeoutIsDisabled()
    {
        var fake = new Fake("desk") { Block = true };
        var notifier = Create(Settings("desk", timeoutSeconds: 1), fake, out _);

        var failure = await notifier.TestAsync(CancellationToken.None);

        Assert.Equal(
            "The plugin notifier 'desk' in plugin 'one' timed out after 1 seconds and is disabled until reload.",
            failure);
    }

    [Fact]
    public void Settings_RejectACommandAndAPluginTogether()
    {
        Assert.Throws<ArgumentException>(() => new OperatorNotifySettings(true, ["x"], null, 0, 10, "desk"));
        Assert.Throws<ArgumentException>(() => new OperatorNotifySettings(true, [], null, 0, 10, "bad name"));
    }

    [Fact]
    public void Store_ReadsAndRoundTripsAPlugin()
    {
        using var root = new TemporaryHome();
        var store = new DiskSettingsStore(root.Home);
        store.LoadOrCreate();
        File.WriteAllText(root.Home.ConfigPath, """{ "operatorNotify": { "plugin": "desk", "events": ["turn"] } }""");

        var loaded = store.Load();
        var notify = loaded.OperatorNotify;
        Assert.True(notify.Enabled);
        Assert.Equal("desk", notify.Plugin);
        Assert.Empty(notify.Command);

        store.Save(loaded);
        var reloaded = store.Load().OperatorNotify;
        Assert.Equal("desk", reloaded.Plugin);
        Assert.Equal([OperatorNotifyEvent.Turn], reloaded.Events);
    }

    private static OperatorNotifySettings Settings(string plugin, int timeoutSeconds = 5) =>
        new(true, [], [OperatorNotifyEvent.Approval], 0, timeoutSeconds, plugin);

    private static OperatorNotifier Create(OperatorNotifySettings settings, Fake fake, out List<string> notes)
    {
        var collected = new List<string>();
        notes = collected;
        var notifier = new OperatorNotifier(() => settings, () => "/work", () => "session-1", collected.Add);
        notifier.UsePlugins(new PluginNotifierSet([new PluginNotifierRegistration("one", fake.Name, fake)]));
        return notifier;
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting.");
            await Task.Delay(20);
        }
    }

    private sealed class Fake(string name) : IPluginNotifier
    {
        private readonly List<PluginNotice> _notices = [];

        public string Name { get; } = name;

        public bool Throw { get; init; }

        public bool Block { get; init; }

        public IReadOnlyList<PluginNotice> Notices
        {
            get
            {
                lock (_notices)
                {
                    return [.. _notices];
                }
            }
        }

        public async Task NotifyAsync(PluginNotice notice, CancellationToken cancellationToken)
        {
            lock (_notices)
            {
                _notices.Add(notice);
            }

            if (Throw)
            {
                throw new InvalidOperationException("secret");
            }

            if (Block)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
        }
    }
}
