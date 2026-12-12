using System.Text;

using Xunit;

using CrystalCode.Commands;
using CrystalCode.Engine.Home;

namespace CrystalCode.Tests.Commands;

public sealed class BashCompletionTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("crystal-completion-");

    [Fact]
    public void CompleteBashLine_ReturnsRootCommandsAndOptions()
    {
        var commands = Complete("crystal ");
        var options = Complete("crystal --prov");

        Assert.Contains("run", commands);
        Assert.Contains("plugins", commands);
        Assert.DoesNotContain("__complete", commands);
        Assert.Equal(["--provider"], options);
    }

    [Theory]
    [InlineData("crystal --approval-model ", "ON")]
    [InlineData("crystal run --format ", "JSON")]
    [InlineData("crystal sessions --from json convert --to sq", "SQLITE")]
    [InlineData("crystal sessions convert --format j", "JSON")]
    [InlineData("crystal sessions convert --to-ho", "--to-home")]
    [InlineData("crystal plugins list --", "--home")]
    [InlineData("crystal tools list --", "--source")]
    [InlineData("crystal mcp list --", "--workspace")]
    [InlineData("crystal --resume --pro", "--provider")]
    [InlineData("crystal plugins ", "list")]
    [InlineData("crystal run --format=js", "--format=JSON")]
    public void CompleteBashLine_UsesTheActiveCommandAndOption(string line, string expected)
    {
        Assert.Contains(expected, Complete(line));
    }

    [Theory]
    [InlineData("crystal run ")]
    [InlineData("crystal run -- --prov")]
    [InlineData("crystal login account ")]
    public void CompleteBashLine_LeavesFreeTextAndAdditionalPositionalsAlone(string line)
    {
        Assert.Empty(Complete(line));
    }

    [Fact]
    public void CompleteBashLine_UsesOnlyTextBeforeTheCursor()
    {
        const string prefix = "crystal run '你好' --form";
        Assert.Equal(["--format"],
            BashCompletion.CompleteBashLine(prefix + " --show-thinking", Encoding.UTF8.GetByteCount(prefix), null, null));
    }

    [Theory]
    [InlineData("3.2.57(1)-release", 31)]
    [InlineData("5.3.0(1)-release", 26)]
    public void CompleteBashLine_UsesTheShellCursorAndReplacementFragment(string version, int point)
    {
        const string line = "crystal run '你🙂' --mode=wo --show-thinking";
        Assert.Equal(["work"], BashCompletion.CompleteBashLine(line, point, version, "wo"));
    }

    [Fact]
    public void CompleteBashLine_FiltersDirectoriesAndPreservesTheTypedPath()
    {
        var workspace = _root.CreateSubdirectory("work space");
        workspace.CreateSubdirectory("project");
        File.WriteAllText(Path.Combine(workspace.FullName, "project.txt"), string.Empty);

        Assert.Equal([$"{workspace.FullName}/project"],
            Complete($"crystal -w '{workspace.FullName}/pro"));
    }

    [Fact]
    public void CompleteBashLine_SessionIdUsesTheSelectedSourceHome()
    {
        var source = new CrystalHome(_root.CreateSubdirectory("source home").FullName);
        new SessionStore(source, new SessionStorageOptions(SessionStorageKind.Json))
            .Save(new SessionDocument { Id = "selected-id" });

        Assert.Equal(["selected-id"],
            Complete($"crystal sessions convert --from json --from-home '{source.Root}' --id sele"));
    }

    [Fact]
    public void CompleteBashLine_UsesTheSameModeCatalogAsLaunch()
    {
        var home = _root.CreateSubdirectory("crystal home");
        var workspace = _root.CreateSubdirectory("workspace");
        WriteMode(home, "fast");
        WriteMode(home, "shadowed");
        WriteMode(home, "disabled", enabled: false);
        WriteMode(workspace.CreateSubdirectory(".crystal"), "shadowed", enabled: false);
        var malformed = home.CreateSubdirectory(Path.Combine("modes", "malformed"));
        File.WriteAllText(Path.Combine(malformed.FullName, "mode.json"), "[]");

        Assert.Equal(["fast", "plan", "work"],
            Complete($"crystal --home='{home.FullName}' -w '{workspace.FullName}' --mode "));
    }

    [Fact]
    public void CompleteBashLine_ReadsProviderFilesBeforeTheHomeIsInitialized()
    {
        File.WriteAllText(Path.Combine(_root.FullName, "providers.json"),
            """
            {
              "gateway": {
                "protocol": "anthropic",
                "baseUri": "https://example.test/v1/",
                "requiresApiKey": false,
                "models": {
                  "judge": {
                    "contextWindow": 200000,
                    "contextWindows": [100000, 200000],
                    "serviceTiers": ["flex", "priority"],
                    "speeds": ["fast"]
                  }
                }
              }
            }
            """);
        var start = $"crystal --home '{_root.FullName}'";

        Assert.Equal(["gateway"], Complete($"{start} --provider gat"));
        Assert.Equal(["judge"], Complete($"{start} -p=gateway -m "));
        Assert.Equal(["fast"], Complete($"{start} -p gateway --model=judge --fast "));
        Assert.Equal(["200000", "200k"], Complete($"{start} --approval-provider=gateway --approval-model-id judge --approval-context 2"));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "config.json")));
    }

    [Fact]
    public void CompleteBashLine_RespectsSavedSideModelSelection()
    {
        File.WriteAllText(Path.Combine(_root.FullName, "config.json"),
            """
            {
              "approvalModel": { "enabled": true, "provider": "reviewer", "model": "judge" },
              "providers": {
                "reviewer": {
                  "protocol": "anthropic",
                  "baseUri": "https://example.test/v1/",
                  "requiresApiKey": false,
                  "models": {
                    "judge": { "contextWindow": 200000, "serviceTiers": ["priority"] }
                  }
                }
              }
            }
            """);

        var start = $"crystal --home '{_root.FullName}'";
        Assert.Equal(["judge"], Complete($"{start} --approval-model-id "));
        Assert.Equal(["priority"], Complete($"{start} --approval-tier "));
    }

    [Fact]
    public void CompleteBashLine_RespectsSessionStorageWithoutInitializingIt()
    {
        var home = new CrystalHome(Path.Combine(_root.FullName, "uninitialized"));
        var start = $"crystal --home '{home.Root}'";
        Assert.Empty(Complete($"{start} -r saved-"));
        Assert.False(Directory.Exists(home.Root));

        new SessionStore(home).Save(new SessionDocument { Id = "saved-sqlite", Workspace = _root.FullName });
        new SessionStore(home, new SessionStorageOptions(SessionStorageKind.Json))
            .Save(new SessionDocument { Id = "saved-json", Workspace = _root.FullName });

        Assert.Equal(["saved-sqlite"], Complete($"{start} -r saved-"));
        Assert.Equal(["saved-json"], Complete($"{start} --session-storage=json --resume=saved-")
            .Select(static candidate => candidate["--resume=".Length..]));
        Assert.Equal(["saved-json", "saved-sqlite"],
            Complete($"{start} --search-all-session-storages on --resume saved-"));
    }

    [Fact]
    public void CompleteBashLine_UsesTheRequestedWorkspaceAndExtensionSource()
    {
        var home = _root.CreateSubdirectory("home");
        var workspace = _root.CreateSubdirectory("workspace");
        var local = workspace.CreateSubdirectory(".crystal");
        File.WriteAllText(Path.Combine(home.FullName, "mcp.json"),
            """{"mcpServers":{"shared":{"command":"unused"},"home-only":{"command":"unused"}}}""");
        File.WriteAllText(Path.Combine(local.FullName, "mcp.json"),
            """{"mcpServers":{"project-only":{"command":"unused"}}}""");

        Assert.Equal(["project-only"],
            Complete($"crystal mcp --home '{home.FullName}' show -w '{workspace.FullName}' --source project "));
    }

    public void Dispose() => _root.Delete(recursive: true);

    private static IReadOnlyList<string> Complete(string line) =>
        BashCompletion.CompleteBashLine(line, Encoding.UTF8.GetByteCount(line), null, null);

    private static void WriteMode(DirectoryInfo root, string name, bool enabled = true)
    {
        var directory = root.CreateSubdirectory(Path.Combine("modes", name));
        var enabledText = enabled ? "true" : "false";
        File.WriteAllText(Path.Combine(directory.FullName, "mode.json"),
            $$"""{"enabled":{{enabledText}},"description":"A custom mode","tools":[]}""");
        File.WriteAllText(Path.Combine(directory.FullName, "prompt.md"), "Custom prompt");
    }
}
