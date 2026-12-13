using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Launch;

using Xunit;

namespace CrystalCode.Engine.Tests.Home.Settings;

public sealed class SessionCategoriesTests
{
    [Theory]
    [InlineData(SessionStorageKind.Sqlite)]
    [InlineData(SessionStorageKind.Json)]
    public void Reload_UsesConfiguredDefaultsWithoutChangingSavedOverrides(SessionStorageKind kind)
    {
        using var root = new TemporaryHome();
        var settings = new DiskSettingsStore(root.Home);
        settings.LoadOrCreate();
        var original = new SessionStore(root.Home, new SessionStorageOptions(kind));
        original.Save(new SessionDocument
        {
            Id = "task",
            Workspace = root.Root,
            Source = "run",
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "task" }]
        });
        Assert.Equal(SessionCategory.Automation, Assert.Single(original.List()).Category);

        File.WriteAllText(root.Home.ConfigPath, """{"sessionCategories":{"run":"interactive"}}""");
        settings.Save(settings.Load());
        var store = SessionLauncher.OpenSessionStore(new SessionLaunchOptions
        {
            Home = root.Root,
            SessionStorage = "sqlite",
            SearchAllSessionStorages = "on"
        });
        var summary = Assert.Single(store.List());
        Assert.Equal(SessionCategory.Interactive, summary.Category);
        Assert.True(store.TrySummarize("task", out var single));
        Assert.Equal(summary, single);
        Assert.True(original.TryLoad("task", out var saved));
        Assert.Null(saved.Category);
        Assert.Null(store.Move("task", SessionCategory.Automation));
        Assert.Equal(SessionCategory.Automation, Assert.Single(store.List()).Category);
        Assert.Null(store.Move("task", null));
        Assert.Equal(SessionCategory.Interactive, Assert.Single(store.List()).Category);
        Assert.Null(store.Move("task", SessionCategory.Archived));

        File.WriteAllText(root.Home.ConfigPath, """{"sessionCategories":{"run":"automation"}}""");
        var reloaded = new SessionStore(root.Home, settings.Load().SessionStorage with { Storage = kind });
        Assert.Equal(SessionCategory.Archived, Assert.Single(reloaded.List()).Category);
        Assert.Null(reloaded.Move("task", null));
        Assert.Equal(SessionCategory.Automation, Assert.Single(reloaded.List()).Category);
    }

    [Fact]
    public void Save_PreservesPartialMappingsAndOmitsUnconfiguredDefaults()
    {
        using var root = new TemporaryHome();
        var settings = new DiskSettingsStore(root.Home);
        settings.LoadOrCreate();
        Assert.DoesNotContain("sessionCategories", File.ReadAllText(root.Home.ConfigPath));
        File.WriteAllText(root.Home.ConfigPath, """
            {"sessionCategories":{"terminal":"automation","server":"archived","bridge":"interactive","web":"automation"}}
            """);
        settings.Save(settings.Load());
        var options = settings.Load().SessionStorage;
        Assert.Equal(SessionCategory.Automation, options.CategoryFor("terminal"));
        Assert.Equal(SessionCategory.Archived, options.CategoryFor("server"));
        Assert.Equal(SessionCategory.Interactive, options.CategoryFor("bridge"));
        Assert.Equal(SessionCategory.Automation, options.CategoryFor("web"));
        Assert.Null(options.CategoryFor("run"));
        Assert.Null(options.CategoryFor(null));
    }

    [Theory]
    [InlineData("invalid", "automation")]
    [InlineData("run", "invalid")]
    public void Load_RejectsInvalidMappings(string source, string category)
    {
        using var root = new TemporaryHome();
        var settings = new DiskSettingsStore(root.Home);
        settings.LoadOrCreate();
        File.WriteAllText(root.Home.ConfigPath, $$$"""{"sessionCategories":{"{{{source}}}":"{{{category}}}"}}""");
        var error = Assert.Throws<InvalidOperationException>(() => settings.Load());
        Assert.Contains("sessionCategories", error.Message);
    }
}
