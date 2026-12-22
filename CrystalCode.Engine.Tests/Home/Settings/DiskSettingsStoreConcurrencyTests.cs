using System.Diagnostics;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Home.Settings.Interfaces;

using Xunit;

namespace CrystalCode.Engine.Tests.Home.Settings;

public sealed class DiskSettingsStoreConcurrencyTests
{
    private const string WorkerHomeVariable = "CRYSTAL_CONFIG_UPDATE_TEST_HOME";
    private const string WorkerTestName =
        "CrystalCode.Engine.Tests.Home.Settings.DiskSettingsStoreConcurrencyTests.Update_PreservesChangesWrittenByAnotherProcess";

    [Fact]
    public async Task Update_PreservesChangesWrittenByAnotherProcess()
    {
        if (Environment.GetEnvironmentVariable(WorkerHomeVariable) is { } workerHome)
        {
            var workerStore = new DiskSettingsStore(new CrystalHome(workerHome));
            var workerBaseline = workerStore.Load();
            ((ISettingsUpdater)workerStore).Update(
                workerBaseline,
                settings => settings.WithVerboseCommands(true),
                workerBaseline.Catalog);
            return;
        }

        using var home = new TemporaryHome();
        var store = new DiskSettingsStore(home.Home);
        store.LoadOrCreate();

        using var worker = new Process();
        worker.StartInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        worker.StartInfo.ArgumentList.Add("vstest");
        worker.StartInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "CrystalCode.Engine.Tests.dll"));
        worker.StartInfo.ArgumentList.Add("--TestCaseFilter:FullyQualifiedName=" + WorkerTestName);
        worker.StartInfo.Environment[WorkerHomeVariable] = home.Root;
        Assert.True(worker.Start());

        var baseline = store.Load();
        ((ISettingsUpdater)store).Update(baseline, settings => settings.WithTheme("dark"), baseline.Catalog);

        try
        {
            await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            worker.Kill(entireProcessTree: true);
            throw;
        }

        var standardOutput = await worker.StandardOutput.ReadToEndAsync();
        var standardError = await worker.StandardError.ReadToEndAsync();
        Assert.True(worker.ExitCode == 0, standardOutput + Environment.NewLine + standardError);

        var saved = store.Load();
        Assert.Equal("dark", saved.Theme);
        Assert.True(saved.VerboseCommands);
    }

    [Fact]
    public async Task UpdateAsync_WaitsWithoutBlockingReadersAndHonorsCancellation()
    {
        using var home = new TemporaryHome();
        var store = new DiskSettingsStore(home.Home);
        store.LoadOrCreate();
        var updater = (ISettingsUpdater)store;

        Task<HarnessSettings> pending;
        using (ConfigurationFileLock.Acquire(home.Home.ConfigPath))
        {
            Assert.Equal("default", store.Load().Theme);
            pending = updater.UpdateAsync(
                store.Load(),
                settings => settings.WithTheme("dark"),
                CancellationToken.None,
                store.Load().Catalog);
            Assert.False(pending.IsCompleted);

            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => updater.UpdateAsync(
                    store.Load(),
                    settings => settings.WithTheme("light"),
                    cancellation.Token,
                    store.Load().Catalog));
        }

        var updated = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("dark", updated.Theme);
    }

    [Fact]
    public void Update_MergesNestedAgentSettingsWhenBaselineOmittedTheObject()
    {
        using var home = new TemporaryHome();
        var store = new DiskSettingsStore(home.Home);
        var baseline = store.LoadOrCreate();
        Assert.DoesNotContain("\"agents\"", File.ReadAllText(home.Home.ConfigPath), StringComparison.Ordinal);

        var otherStore = new DiskSettingsStore(home.Home);
        var latest = otherStore.Load();
        ((ISettingsUpdater)otherStore).Update(
            latest,
            settings => settings.WithAgents(settings.Agents with
            {
                MaxConcurrent = 3,
                Explore = new AgentModelSettings { Provider = "local", Model = "latest-model" }
            }),
            latest.Catalog);

        var updated = ((ISettingsUpdater)store).Update(
            baseline,
            settings => settings.WithAgents(settings.Agents with { Enabled = true }),
            baseline.Catalog);

        Assert.True(updated.Agents.Enabled);
        Assert.Equal(3, updated.Agents.MaxConcurrent);
        Assert.Equal("local", updated.Agents.Explore.Provider);
        Assert.Equal("latest-model", updated.Agents.Explore.Model);
        var savedJson = File.ReadAllText(home.Home.ConfigPath);
        Assert.DoesNotContain("\"topicModel\"", savedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"compactionModel\"", savedJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpdateAsync_UsesTheResolvedConfigTargetForItsLockAndWrite()
    {
        using var home = new TemporaryHome();
        var target = Path.Combine(home.Root, "dotfiles", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "{}");
        File.CreateSymbolicLink(home.Home.ConfigPath, target);

        var store = new DiskSettingsStore(home.Home);
        var baseline = store.Load();
        var updater = (ISettingsUpdater)store;
        Task<HarnessSettings> pending;
        using (ConfigurationFileLock.Acquire(target))
        {
            pending = updater.UpdateAsync(
                baseline,
                settings => settings.WithTheme("dark"),
                CancellationToken.None,
                baseline.Catalog);

            Assert.False(pending.IsCompleted);
            Assert.True(File.Exists(target + ".lock"));
            Assert.False(File.Exists(home.Home.ConfigPath + ".lock"));
        }

        var updated = await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("dark", updated.Theme);
        Assert.NotNull(new FileInfo(home.Home.ConfigPath).LinkTarget);
        Assert.Equal("dark", new DiskSettingsStore(home.Home).Load().Theme);
    }
}
