using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Reasoning;

using CrystalCode.Commands;
using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Web;
using CrystalCode.Run;
using CrystalCode.Terminal;

using Xunit;

namespace CrystalCode.Tests.Run;

public sealed class TaskRunHostTests
{
    private const string HiddenThinking = "trace-not-for-ci";

    private const string AllowReview =
        """
        {
          "outcome": "allow",
          "risk_level": "low",
          "user_authorization": "high",
          "rationale": "The task asked for this command."
        }
        """;

    [Theory]
    [InlineData("read", "read", "full", true)]
    [InlineData("write", "write", "full", true)]
    [InlineData("read", "write", "full", true)]
    [InlineData("read", "write", "edit", false)]
    public async Task DirectoryAccess_SeedsSessionWithoutChangingPreferences(
        string access, string tool, string approval, bool writesAllowed)
    {
        using var fixture = new RunFixture();
        var directory = Directory.CreateDirectory(Path.Combine(fixture.Home, "reference")).FullName;
        var file = Path.Combine(directory, "note.txt");
        await File.WriteAllTextAsync(file, "original");
        var settings = new TaskRunSettings
        {
            TaskText = "Use the reference", Home = fixture.Home, Workspace = fixture.Workspace,
            Provider = "ollama", Model = "qwen3:8b", Approval = approval,
            Skills = "off", ExternalTools = "off", Duration = "60",
            AllowRead = access == "read" ? [directory] : [],
            AllowWrite = access == "write" ? [directory] : []
        };
        var client = new ScriptedRunClient(AllowReview,
            ToolRound("c1", tool, JsonSerializer.Serialize(new { path = file, contents = "changed" })),
            TextRound("done"));

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Equal(tool == "write" && writesAllowed ? "changed" : "original", await File.ReadAllTextAsync(file));
        if (!writesAllowed)
        {
            Assert.Contains("read-only", result.Output, StringComparison.Ordinal);
        }

        var store = new SessionStore(new CrystalHome(fixture.Home));
        Assert.True(store.TryLoadLatest(fixture.Workspace, out var saved));
        Assert.Equal(access, Assert.Single(saved.Access).Mode);
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public async Task Completed_PrintsTheReplyAndKeepsSavedSettings()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(
            AllowReview,
            TextRound("Hello there.", HiddenThinking));

        var result = await fixture.RunAsync(client, "Say hello");

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Contains("Hello there.", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(HiddenThinking, result.Output, StringComparison.Ordinal);
        Assert.Contains("Resume with crystal --resume ", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Stopped", result.Output, StringComparison.Ordinal);
        Assert.Equal(string.Empty, result.Error);
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public async Task Execute_OffersBuiltInSearchWithPluginDiscoveryOff()
    {
        using var fixture = new RunFixture();
        var store = new DiskSettingsStore(new CrystalHome(fixture.Home));
        store.Save(store.Load().WithPlugins(false));
        var client = new ScriptedRunClient(AllowReview, TextRound("Done."));

        var result = await fixture.RunAsync(client, "Check the available tools");

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Contains(WebSearchTool.ToolName, client.ToolNames);
        Assert.Contains(WebFetchTool.ToolName, client.ToolNames);
        Assert.False(store.Load().Plugins);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("on", true)]
    [InlineData("off", false)]
    public async Task RichFormat_RespectsCardSelectionAndKeepsMarkdownAndColor(string? cards, bool showCards)
    {
        using var fixture = new RunFixture();
        var settings = Copy(fixture.Settings("Say hello"), format: "rich", cards: cards);
        var result = await fixture.RunAsync(
            new ScriptedRunClient(AllowReview, TextRound("Hello **there**.")),
            settings,
            colorOutput: true);

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Contains("[Round (1)]", result.Output, StringComparison.Ordinal);
        Assert.Contains("there", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("**there**", result.Output, StringComparison.Ordinal);
        Assert.Equal(showCards, result.Output.Contains('╭'));
        Assert.Contains("[Run]", result.Output, StringComparison.Ordinal);
        Assert.Contains("  Completed", result.Output, StringComparison.Ordinal);
        Assert.Contains("\u001b[", result.Output, StringComparison.Ordinal);
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public async Task RichFormat_RejectsAnUnknownCardValue()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("unused"));
        var settings = Copy(fixture.Settings("Say hello"), format: "rich", cards: "maybe");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Invalid, result.Code);
        Assert.Contains("--cards must be on or off.", result.Error, StringComparison.Ordinal);
        Assert.Empty(result.Output);
        Assert.Equal(0, client.RequestCount);
    }

    [Fact]
    public async Task UntrustedWorkspace_IsDeniedWithoutCreatingASession()
    {
        using var fixture = new RunFixture();
        var untrusted = Directory.CreateTempSubdirectory("crystal-run-untrusted-").FullName;
        try
        {
            var result = await fixture.RunAsync(
                new ScriptedRunClient(AllowReview, TextRound("should not run")),
                WorkspaceSettings(fixture, untrusted, workspaceTrust: "on"));

            Assert.Equal(RunExit.Denied, result.Code);
            Assert.Contains("not trusted", result.Error, StringComparison.Ordinal);
            Assert.Contains("--workspace-trust off", result.Error, StringComparison.Ordinal);
            Assert.Equal($"[Run]{Environment.NewLine}Denied (Workspace untrusted){Environment.NewLine}", result.Output);
            Assert.False(new WorkspaceTrustStore(new CrystalHome(fixture.Home)).Contains(untrusted));
            fixture.AssertSettingsUnchanged();
        }
        finally
        {
            Directory.Delete(untrusted, recursive: true);
        }
    }

    [Fact]
    public async Task UntrustedWorkspace_StaysDeniedWhenInteractiveTrustIsOff()
    {
        using var fixture = new RunFixture();
        var untrusted = Directory.CreateTempSubdirectory("crystal-run-untrusted-").FullName;
        try
        {
            File.WriteAllText(
                Path.Combine(fixture.Home, "config.json"),
                """
                {
                  "provider": "ollama",
                  "model": "qwen3:8b",
                  "workspaceTrust": false
                }
                """);

            var result = await fixture.RunAsync(
                new ScriptedRunClient(AllowReview, TextRound("should not run")),
                WorkspaceSettings(fixture, untrusted, workspaceTrust: null));

            Assert.Equal(RunExit.Denied, result.Code);
            Assert.Contains("not trusted", result.Error, StringComparison.Ordinal);
            Assert.Contains(
                "\"workspaceTrust\": false",
                File.ReadAllText(Path.Combine(fixture.Home, "config.json")),
                StringComparison.Ordinal);
            Assert.False(new WorkspaceTrustStore(new CrystalHome(fixture.Home)).Contains(untrusted));
        }
        finally
        {
            Directory.Delete(untrusted, recursive: true);
        }
    }

    [Fact]
    public async Task OperatorSpace_RunsWithoutRecordingTrust()
    {
        using var fixture = new RunFixture();
        Directory.CreateDirectory(Path.Combine(fixture.Home, ".git"));
        var space = OperatorSpace.EnsureCreated(new CrystalHome(fixture.Home));
        var before = File.ReadAllText(Path.Combine(fixture.Home, "trusted.json"));

        var result = await fixture.RunAsync(
            new ScriptedRunClient(AllowReview, TextRound("Hello there.")),
            WorkspaceSettings(fixture, space, workspaceTrust: "on"));

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Contains("Hello there.", result.Output, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Path.Combine(fixture.Home, "trusted.json")));
        Assert.DoesNotContain(space, before, StringComparison.Ordinal);
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public async Task DisableTool_OmitsTheBuiltInAndDoesNotSave()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("Hello there."));
        var settings = fixture.Settings("Say hello");
        settings = new TaskRunSettings
        {
            TaskText = settings.TaskText,
            Home = settings.Home,
            Workspace = settings.Workspace,
            Provider = settings.Provider,
            Model = settings.Model,
            Skills = settings.Skills,
            ExternalTools = settings.ExternalTools,
            Duration = settings.Duration,
            DisableTool = ["read", "bash"]
        };

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Contains("Disabled built-in tools  read, bash", result.Output, StringComparison.Ordinal);
        Assert.Contains("Do not call them.", client.SystemText, StringComparison.Ordinal);
        Assert.DoesNotContain(client.ToolNames, name => name == "read");
        Assert.DoesNotContain(client.ToolNames, name => name == "bash");
        Assert.Contains(client.ToolNames, name => name == "edit");
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public async Task SpaceFlag_CreatesTheOperatorSpaceAndRunsThere()
    {
        using var fixture = new RunFixture();
        Directory.CreateDirectory(Path.Combine(fixture.Home, ".git"));
        var home = new CrystalHome(fixture.Home);
        var space = OperatorSpace.Resolve(home);
        var before = File.ReadAllText(Path.Combine(fixture.Home, "trusted.json"));
        var settings = fixture.Settings("Say hello");

        var result = await fixture.RunAsync(
            new ScriptedRunClient(AllowReview, TextRound("Hello there.")),
            new TaskRunSettings
            {
                TaskText = settings.TaskText,
                Home = settings.Home,
                Space = true,
                Provider = settings.Provider,
                Model = settings.Model,
                Skills = settings.Skills,
                ExternalTools = settings.ExternalTools,
                Duration = settings.Duration,
                WorkspaceTrust = "on"
            });

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Contains("Hello there.", result.Output, StringComparison.Ordinal);
        Assert.True(Directory.Exists(space));
        Assert.Equal(before, File.ReadAllText(Path.Combine(fixture.Home, "trusted.json")));
        var summary = Assert.Single(new SessionStore(home).List(space));
        Assert.Equal("run", summary.Source);
        Assert.Equal(SessionCategory.Automation, summary.Category);
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public async Task SpaceFlag_RejectsAWorkspacePath()
    {
        using var fixture = new RunFixture();
        var settings = fixture.Settings("Say hello");

        var result = await fixture.RunAsync(
            new ScriptedRunClient(AllowReview, TextRound("should not run")),
            new TaskRunSettings
            {
                TaskText = settings.TaskText,
                Home = settings.Home,
                Workspace = fixture.Workspace,
                Space = true,
                Provider = settings.Provider,
                Model = settings.Model,
                Skills = settings.Skills,
                ExternalTools = settings.ExternalTools,
                Duration = settings.Duration
            });

        Assert.Equal(RunExit.Invalid, result.Code);
        Assert.Contains("--workspace", result.Error, StringComparison.Ordinal);
        Assert.Equal($"[Run]{Environment.NewLine}Invalid (Launch failed){Environment.NewLine}", result.Output);
        Assert.False(Directory.Exists(OperatorSpace.Resolve(new CrystalHome(fixture.Home))));
    }

    [Fact]
    public async Task WorkspaceTrustOff_RunsWithoutRecordingTheDirectory()
    {
        using var fixture = new RunFixture();
        var untrusted = Directory.CreateTempSubdirectory("crystal-run-untrusted-").FullName;
        try
        {
            var result = await fixture.RunAsync(
                new ScriptedRunClient(AllowReview, TextRound("Hello there.")),
                WorkspaceSettings(fixture, untrusted, workspaceTrust: "off"));

            Assert.Equal(RunExit.Completed, result.Code);
            Assert.Contains("Hello there.", result.Output, StringComparison.Ordinal);
            Assert.False(new WorkspaceTrustStore(new CrystalHome(fixture.Home)).Contains(untrusted));
            fixture.AssertSettingsUnchanged();
        }
        finally
        {
            Directory.Delete(untrusted, recursive: true);
        }
    }

    [Fact]
    public async Task WorkspaceTrust_RejectsAValueOtherThanOnOrOff()
    {
        using var fixture = new RunFixture();
        var result = await fixture.RunAsync(
            new ScriptedRunClient(AllowReview, TextRound("should not run")),
            WorkspaceSettings(fixture, fixture.Workspace, workspaceTrust: "maybe"));

        Assert.Equal(RunExit.Invalid, result.Code);
        Assert.Contains("on or off", result.Error, StringComparison.Ordinal);
        Assert.Equal($"[Run]{Environment.NewLine}Invalid (Invalid workspace trust){Environment.NewLine}", result.Output);
    }

    [Fact]
    public async Task ShowThinking_PrintsReasoningWhenRequested()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(
            AllowReview,
            TextRound("Hello there.", HiddenThinking));
        var settings = fixture.Settings("Say hello");
        settings = new TaskRunSettings
        {
            TaskText = settings.TaskText,
            Home = settings.Home,
            Workspace = settings.Workspace,
            Provider = settings.Provider,
            Model = settings.Model,
            Skills = settings.Skills,
            ExternalTools = settings.ExternalTools,
            Duration = settings.Duration,
            ShowThinking = true
        };

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Contains("[Thinking]", result.Output, StringComparison.Ordinal);
        Assert.Contains("[Assistant]", result.Output, StringComparison.Ordinal);
        Assert.Contains(HiddenThinking, result.Output, StringComparison.Ordinal);
        Assert.Contains("Hello there.", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReviewAllow_RunsTheShellCommand()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(
            AllowReview,
            ToolRound("c1", "bash", """{"command":"printf ready > ran.txt"}"""),
            TextRound("Wrote it."));
        var settings = fixture.Settings("Create the marker file");
        settings = Copy(settings, approval: "review");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Contains("printf ready > ran.txt", result.Output, StringComparison.Ordinal);
        Assert.Contains("Wrote it.", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("declined", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("ready", await File.ReadAllTextAsync(Path.Combine(fixture.Workspace, "ran.txt")));
        fixture.AssertSettingsUnchanged();
        Assert.Equal(ApprovalMode.Default, fixture.Reload().Approval);
    }

    [Fact]
    public async Task OperatorPrompt_DeniesTheShellAndExitsNonZero()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(
            AllowReview,
            ToolRound("c1", "bash", """{"command":"printf ready > ran.txt"}"""),
            TextRound("I could not run it."));

        var result = await fixture.RunAsync(client, "Create the marker file");

        Assert.Equal(RunExit.Denied, result.Code);
        Assert.Contains("The user declined this action.", result.Output, StringComparison.Ordinal);
        Assert.Contains($"[Run]{Environment.NewLine}Denied (Operator prompt denied)", result.Output, StringComparison.Ordinal);
        Assert.Contains("I could not run it.", result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(fixture.Workspace, "ran.txt")));
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public async Task OperatorPrompt_DoesNotRunTheSavedNotificationCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new RunFixture();
        File.WriteAllText(
            Path.Combine(fixture.Home, "config.json"),
            """
            {
              "provider": "ollama",
              "model": "qwen3:8b",
              "operatorNotify": {
                "command": ["/bin/sh", "-c", "printf x > notified.txt"],
                "events": ["approval", "turn"]
              }
            }
            """);
        var client = new ScriptedRunClient(
            AllowReview,
            ToolRound("c1", "bash", """{"command":"printf ready > ran.txt"}"""),
            TextRound("I could not run it."));

        var result = await fixture.RunAsync(client, "Create the marker file");
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.Equal(RunExit.Denied, result.Code);
        Assert.False(File.Exists(Path.Combine(fixture.Workspace, "notified.txt")));
        Assert.True(fixture.Reload().OperatorNotify.Enabled);
    }

    [Fact]
    public async Task ModelCallBudget_StopsBeforeTheNextRound()
    {
        using var fixture = new RunFixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Workspace, "notes.txt"), "alpha");
        var client = new ScriptedRunClient(
            AllowReview,
            ToolRound("c1", "read", """{"path":"notes.txt"}"""),
            TextRound("This round should not run."));
        var settings = Copy(fixture.Settings("Read the notes"), modelCalls: "1");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Limited, result.Code);
        Assert.Contains("alpha", result.Output, StringComparison.Ordinal);
        Assert.Contains($"[Run]{Environment.NewLine}Limited (Model call limit reached)", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("This round should not run.", result.Output, StringComparison.Ordinal);
        Assert.Equal(
            TurnLimits.DefaultMaximumModelCalls,
            fixture.Reload().ExecutionBudget.MaximumModelCalls);
    }

    [Fact]
    public async Task PlanMode_DoesNotRunBash()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(
            AllowReview,
            ToolRound("c1", "bash", """{"command":"printf ready > ran.txt"}"""),
            TextRound("Plan cannot run commands."));
        var settings = Copy(fixture.Settings("Create the marker file"), plan: true);

        var result = await fixture.RunAsync(client, settings);

        // The model is told the tool is unavailable and gets another round,
        // instead of the whole run failing.
        Assert.Contains("Tool 'bash' is not available.", result.Output, StringComparison.Ordinal);
        Assert.Contains("Plan cannot run commands.", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("[Stopped] failed", result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(fixture.Workspace, "ran.txt")));
    }

    [Fact]
    public async Task Stdin_SuppliesTheTaskWhenNoArgumentIsPresent()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("Ack"));
        var settings = fixture.Settings(task: null);

        var result = await fixture.RunAsync(
            client,
            settings,
            input: new StringReader("from stdin"),
            inputRedirected: true);

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Contains("Ack", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingTask_DoesNotReadATerminal()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("should not run"));

        var result = await fixture.RunAsync(
            client,
            fixture.Settings(task: null),
            input: new StringReader("from stdin"),
            inputRedirected: false);

        Assert.Equal(RunExit.Invalid, result.Code);
        Assert.Contains("Pass a task", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("Session saved", result.Output, StringComparison.Ordinal);
        Assert.Equal(0, client.RequestCount);
    }

    [Fact]
    public async Task MissingPromptSet_ExitsInvalidWithoutChangingSettings()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("unused"));
        var settings = Copy(fixture.Settings("hello"), promptSet: "missing-set");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Invalid, result.Code);
        Assert.Contains("Prompt set not found  missing-set", result.Error, StringComparison.Ordinal);
        Assert.Equal(0, client.RequestCount);
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public async Task JsonFormat_PrintsOneObjectPerLine()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(
            AllowReview,
            TextRound("Hello there.", HiddenThinking));
        var settings = Copy(fixture.Settings("Say hello"), format: "json");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Equal(string.Empty, result.Error);
        var events = ReadEvents(result.Output);
        Assert.Contains(events, static item => item.GetProperty("type").GetString() == "text"
            && item.GetProperty("text").GetString() == "Hello there.");
        Assert.Contains(events, static item => item.GetProperty("type").GetString() == "turn_started");
        Assert.Contains(events, static item =>
            item.GetProperty("type").GetString() == "turn_finished"
            && item.GetProperty("reason").GetString() == "completed");
        Assert.Equal("run_started", events[0].GetProperty("type").GetString());
        Assert.False(events[0].TryGetProperty("sessionID", out _));
        var final = Assert.Single(events, static item => item.GetProperty("type").GetString() == "run_finished");
        Assert.Equal(events[^1], final);
        var sessionId = final.GetProperty("sessionID").GetString();
        Assert.False(string.IsNullOrWhiteSpace(sessionId));
        Assert.True(final.GetProperty("sessionSaved").GetBoolean());
        Assert.DoesNotContain(events, static item => item.GetProperty("type").GetString() == "reasoning");
        Assert.All(events.Where(item => item.TryGetProperty("sessionID", out _)),
            item => Assert.Equal(sessionId, item.GetProperty("sessionID").GetString()));
        Assert.DoesNotContain(HiddenThinking, result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task JsonFormat_IncludesReasoningWhenRequested()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("Hello there.", HiddenThinking));
        var settings = Copy(fixture.Settings("Say hello"), format: "json", showThinking: true);

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Completed, result.Code);
        var events = ReadEvents(result.Output);
        Assert.Contains(events, static item => item.GetProperty("type").GetString() == "reasoning"
            && item.GetProperty("text").GetString() == HiddenThinking);
    }

    [Fact]
    public async Task JsonFormat_ReportsACompletedTool()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(
            AllowReview,
            ToolRound("c1", "bash", """{"command":"printf ready > ran.txt"}"""),
            TextRound("Wrote it."));
        var settings = Copy(fixture.Settings("Create the marker file"), approval: "review", format: "json");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Completed, result.Code);
        var events = ReadEvents(result.Output);
        var tool = Assert.Single(events, static item => item.GetProperty("type").GetString() == "tool_result");
        Assert.Equal("bash", tool.GetProperty("name").GetString());
        Assert.Equal("c1", tool.GetProperty("callId").GetString());
        Assert.Equal("success", tool.GetProperty("status").GetString());
        Assert.Equal("printf ready > ran.txt", tool.GetProperty("arguments").GetProperty("command").GetString());
        Assert.Contains("exit 0", tool.GetProperty("output").GetString(), StringComparison.Ordinal);
        Assert.Equal("ready", await File.ReadAllTextAsync(Path.Combine(fixture.Workspace, "ran.txt")));
    }

    [Fact]
    public async Task JsonFormat_ReportsADeniedTool()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(
            AllowReview,
            ToolRound("c1", "bash", """{"command":"printf ready > ran.txt"}"""),
            TextRound("I could not run it."));
        var settings = Copy(fixture.Settings("Create the marker file"), format: "json");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Denied, result.Code);
        var events = ReadEvents(result.Output);
        var tool = Assert.Single(events, static item => item.GetProperty("type").GetString() == "tool_result");
        Assert.Equal("failure", tool.GetProperty("status").GetString());
        Assert.Contains("The user declined this action.", tool.GetProperty("output").GetString(), StringComparison.Ordinal);
        var final = Assert.Single(events, static item => item.GetProperty("type").GetString() == "run_finished");
        Assert.Equal("denied", final.GetProperty("status").GetString());
        Assert.Equal("operator_unavailable", final.GetProperty("reasonCode").GetString());
        Assert.False(File.Exists(Path.Combine(fixture.Workspace, "ran.txt")));
    }

    [Fact]
    public async Task JsonFormat_ReportsAFailedRequestWithExitTwo()
    {
        using var fixture = new RunFixture();
        File.WriteAllText(
            Path.Combine(fixture.Home, "config.json"),
            """
            {
              "provider": "ollama",
              "model": "qwen3:8b",
              "retry": { "enabled": false }
            }
            """);
        var client = new ScriptedRunClient(AllowReview)
        {
            Failure = new TaskCanceledException("The request timed out.")
        };
        var settings = Copy(fixture.Settings("Say hello"), format: "json");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Failed, result.Code);
        Assert.Equal(string.Empty, result.Error);
        var events = ReadEvents(result.Output);
        Assert.Contains(events, static item => item.GetProperty("type").GetString() == "error"
            && item.GetProperty("reasonCode").GetString() == "turn_failed");
        var finish = Assert.Single(events, static item => item.GetProperty("type").GetString() == "turn_finished");
        Assert.Equal("failed", finish.GetProperty("reason").GetString());
        var final = Assert.Single(events, static item => item.GetProperty("type").GetString() == "run_finished");
        Assert.Equal("failed", final.GetProperty("status").GetString());
        Assert.Equal(RunExit.Failed, final.GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public async Task JsonFormat_ReportsTurnUsageTotals()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(
            AllowReview,
            [.. ToolRound("c1", "read", """{"path":"missing.txt"}"""), new ChatUsageReceived(new TokenUsage(10, 2))],
            [.. TextRound("Done."), new ChatUsageReceived(new TokenUsage(25, 3))]);
        var settings = Copy(fixture.Settings("Read it"), format: "json");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Completed, result.Code);
        var finish = Assert.Single(ReadEvents(result.Output), static item => item.GetProperty("type").GetString() == "turn_finished");
        Assert.Equal(2, finish.GetProperty("modelCalls").GetInt32());
        Assert.Equal(35, finish.GetProperty("usage").GetProperty("inputTokens").GetInt64());
        Assert.Equal(5, finish.GetProperty("usage").GetProperty("outputTokens").GetInt64());
        Assert.Equal(25, finish.GetProperty("lastRequestUsage").GetProperty("inputTokens").GetInt64());
        Assert.Equal(35, finish.GetProperty("cumulativeUsage").GetProperty("inputTokens").GetInt64());
    }

    [Theory]
    [InlineData("review", "allow", "completed", 0)]
    [InlineData("review", "deny", "completed", 0)]
    [InlineData("review", "error", "denied", 4)]
    [InlineData("auto", "operator", "denied", 4)]
    public async Task JsonFormat_SeparatesRoundsApprovalAndRunResult(
        string mode, string review, string status, int exit)
    {
        using var fixture = new RunFixture();
        var reply = review switch
        {
            "deny" => AllowReview.Replace("\"allow\"", "\"deny\"", StringComparison.Ordinal),
            "error" => "This review is unusable.",
            _ => AllowReview
        };
        var client = new ScriptedRunClient(reply,
            [.. ToolRound("c1", "bash", """{"command":"printf ready > ran.txt"}"""), new ChatUsageReceived(new TokenUsage(10, 2))],
            [.. TextRound("Done.  "), new ChatUsageReceived(new TokenUsage(25, 3))]);
        var settings = Copy(fixture.Settings("Create the marker file"), approval: mode == "auto" ? null : mode, format: "json");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(exit, result.Code);
        var events = ReadEvents(result.Output);
        Assert.Equal(Enumerable.Range(1, events.Count), events.Select(item => item.GetProperty("sequence").GetInt32()));
        var rounds = events.Where(item => item.GetProperty("type").GetString() == "round_finished").ToArray();
        Assert.Equal([1, 2], rounds.Select(item => item.GetProperty("round").GetInt32()));
        Assert.Equal(10, rounds[0].GetProperty("usage").GetProperty("inputTokens").GetInt64());
        Assert.Equal(35, Assert.Single(events, item => item.GetProperty("type").GetString() == "turn_finished")
            .GetProperty("usage").GetProperty("inputTokens").GetInt64());
        var decisions = events.Where(item => item.GetProperty("type").GetString() == "approval").ToArray();
        Assert.All(decisions, item => Assert.Equal("c1", item.GetProperty("callId").GetString()));
        if (review == "operator")
        {
            Assert.Equal("operator_unavailable", Assert.Single(decisions).GetProperty("reasonCode").GetString());
        }
        else
        {
            Assert.Contains(decisions, item => item.GetProperty("stage").GetString() == "primary"
                && item.GetProperty("outcome").GetString() == review);
        }

        var tool = Assert.Single(events, item => item.GetProperty("type").GetString() == "tool_result");
        Assert.Equal(review == "allow" ? "success" : "failure", tool.GetProperty("status").GetString());
        Assert.Equal("run_finished", events[^1].GetProperty("type").GetString());
        Assert.Equal(status, events[^1].GetProperty("status").GetString());
        Assert.Equal(exit, events[^1].GetProperty("exitCode").GetInt32());
        Assert.True(events[^1].GetProperty("sessionSaved").GetBoolean());
        Assert.All(decisions, item => Assert.False(item.TryGetProperty("rationale", out _)));
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public async Task JsonFormat_PreCancelledInputHasATerminalResult()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await TaskRunHost.ExecuteAsync(new TaskRunSettings { Format = "json" },
            TextReader.Null, output, error, true, null, new CancellationToken(canceled: true));

        Assert.Equal(RunExit.Interrupted, code);
        var events = ReadEvents(output.ToString());
        Assert.Equal(["run_started", "run_finished"], events.Select(item => item.GetProperty("type").GetString()));
        Assert.Equal(code, events[^1].GetProperty("exitCode").GetInt32());
        Assert.False(events[^1].TryGetProperty("sessionID", out _));
    }

    [Fact]
    public async Task JsonFormat_CancellationWhileTheModelIsRunningClosesTheRound()
    {
        using var fixture = new RunFixture();
        using var stop = new CancellationTokenSource();
        var client = new ScriptedRunClient(AllowReview, TextRound("unused")) { OnRequest = stop.Cancel };
        var settings = Copy(fixture.Settings("Say hello"), format: "json");

        var result = await fixture.RunAsync(client, settings, cancellationToken: stop.Token);

        Assert.Equal(RunExit.Interrupted, result.Code);
        var events = ReadEvents(result.Output);
        var round = Assert.Single(events, item => item.GetProperty("type").GetString() == "round_finished");
        Assert.Equal("interrupted", round.GetProperty("reason").GetString());
        Assert.Equal("run_finished", events[^1].GetProperty("type").GetString());
        Assert.Equal("interrupted", events[^1].GetProperty("turnStopReason").GetString());
        Assert.Equal(result.Code, events[^1].GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public async Task JsonFormat_StillFinishesWhenSessionSaveFails()
    {
        using var fixture = new RunFixture();
        var home = new CrystalHome(fixture.Home);
        var client = new ScriptedRunClient(AllowReview, TextRound("Done."));
        var settings = Copy(fixture.Settings("Say hello"), format: "json");
        // A directory blocks the database file even when the test runs as root.
        Directory.CreateDirectory(Path.Combine(home.Root, "sessions.db"));

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Failed, result.Code);
        var events = ReadEvents(result.Output);
        var round = Assert.Single(events, static item => item.GetProperty("type").GetString() == "round_finished");
        Assert.Equal("completed", round.GetProperty("reason").GetString());
        var final = events[^1];
        Assert.Equal("run_finished", final.GetProperty("type").GetString());
        Assert.Equal("session_close_failed", final.GetProperty("closeFailure").GetString());
        Assert.Equal(result.Code, final.GetProperty("exitCode").GetInt32());
        Assert.False(final.TryGetProperty("sessionSaved", out _));
        Assert.True(new SessionStore(home).TryLock(final.GetProperty("sessionID").GetString()!, out var released));
        released.Dispose();
    }

    [Fact]
    public async Task JsonFormat_ReportsUnavailableQuestionWithItsCallId()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview,
            ToolRound("question-1", "question",
                """{"questions":[{"header":"Choice","question":"Which option?","options":[{"label":"A","description":"First"}]}]}"""),
            TextRound("I will proceed."));
        var settings = Copy(fixture.Settings("Ask about a choice"), format: "json");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Denied, result.Code);
        var events = ReadEvents(result.Output);
        var input = Assert.Single(events, item => item.GetProperty("type").GetString() == "input_unavailable");
        Assert.Equal("question", input.GetProperty("source").GetString());
        Assert.Equal("question-1", input.GetProperty("callId").GetString());
        Assert.Equal("operator_unavailable", events[^1].GetProperty("reasonCode").GetString());
    }

    [Fact]
    public async Task JsonFormat_ModelBudgetDoesNotCreateAnEmptyRound()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview,
            ToolRound("read-1", "read", """{"path":"missing.txt"}"""));
        var settings = Copy(fixture.Settings("Read a file"), modelCalls: "1", format: "json");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Limited, result.Code);
        var events = ReadEvents(result.Output);
        Assert.Single(events, item => item.GetProperty("type").GetString() == "round_started");
        Assert.Single(events, item => item.GetProperty("type").GetString() == "round_finished");
        Assert.Equal("model_call_limit_reached", events[^1].GetProperty("reasonCode").GetString());
    }

    [Fact]
    public async Task JsonFormat_BrokenOutputReturnsFailure()
    {
        using var output = new BrokenWriter();
        using var error = new StringWriter();
        var code = await TaskRunHost.ExecuteAsync(new TaskRunSettings { Format = "json" },
            TextReader.Null, output, error, true, null, CancellationToken.None);

        Assert.Equal(RunExit.Failed, code);
        Assert.Equal(1, output.Attempts);
        Assert.Contains("Could not write run output to stdout.", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task JsonFormat_RejectsAnUnknownName()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("unused"));
        var settings = Copy(fixture.Settings("hello"), format: "yaml");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Invalid, result.Code);
        Assert.Contains("Format must be default, rich, or json.", result.Error, StringComparison.Ordinal);
        Assert.Equal(string.Empty, result.Output);
        Assert.Equal(0, client.RequestCount);
    }

    [Fact]
    public async Task Pursue_RunsTheTaskAsAnObjectiveUntilTheCheckerFindsItMet()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(
            AllowReview,
            TextRound("Part one."),
            TextRound("""{"verdict":"continue","reason":"More to do.","nextStep":"Finish it."}"""),
            TextRound("Part two."),
            TextRound("""{"verdict":"done","reason":"Met.","evidence":[4]}"""));
        var plain = fixture.Settings("Do the thing");
        var settings = new TaskRunSettings
        {
            TaskText = plain.TaskText, Home = plain.Home, Workspace = plain.Workspace, Provider = plain.Provider,
            Model = plain.Model, Skills = "off", ExternalTools = "off", Duration = "60", Pursue = true, Format = "json"
        };

        var result = await fixture.RunAsync(client, settings);

        Assert.True(result.Code == RunExit.Completed, result.Output + result.Error);
        var events = ReadEvents(result.Output);
        Assert.Equal(2, events.Count(item => item.GetProperty("type").GetString() == "pursue_check"));
        Assert.Contains(events, item => item.GetProperty("type").GetString() == "pursue"
            && item.GetProperty("status").GetString() == "complete");
        Assert.Single(events, item => item.GetProperty("type").GetString() == "turn_started");
        Assert.Equal([1, 2], events.Where(item => item.GetProperty("type").GetString() == "round_started")
            .Select(item => item.GetProperty("round").GetInt32()));
        Assert.Equal("complete", events[^1].GetProperty("pursueStatus").GetString());
    }

    [Theory]
    [InlineData("/approval full")]
    [InlineData("/title Changed")]
    public async Task SlashCommand_DoesNotChangeSettings(string command)
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("unused"));

        var result = await fixture.RunAsync(client, command);

        Assert.Equal(RunExit.Invalid, result.Code);
        Assert.Contains("slash command", result.Error, StringComparison.Ordinal);
        Assert.Equal(ApprovalMode.Default, fixture.Reload().Approval);
        Assert.Equal(0, client.RequestCount);
    }

    [Fact]
    public async Task PromptAttachment_MissingNameDoesNotStart()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("unused"));
        var settings = Copy(fixture.Settings("Say hello"), promptAttachment: ["alpha"]);

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Invalid, result.Code);
        Assert.Contains("Prompt attachment not found  alpha", result.Error, StringComparison.Ordinal);
        Assert.Equal(0, client.RequestCount);
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public async Task PromptAttachment_AppendsADisabledAttachmentWithoutWritingIt()
    {
        using var fixture = new RunFixture();
        var directory = Path.Combine(fixture.Home, "prompt-attachments", "alpha");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "work.md"), "ALPHA");
        File.WriteAllText(
            Path.Combine(directory, "prompt.json"),
            "{\n  \"enabled\": false\n}\n");
        var client = new ScriptedRunClient(AllowReview, TextRound("Done."));
        var settings = Copy(fixture.Settings("Say hello"), promptAttachment: ["alpha"]);

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Contains("Prompt attachment 'alpha' is forced for this process.", result.Output, StringComparison.Ordinal);
        Assert.Contains("\"enabled\": false", File.ReadAllText(Path.Combine(directory, "prompt.json")), StringComparison.Ordinal);
        fixture.AssertSettingsUnchanged();
        Assert.DoesNotContain("promptAttachments", File.ReadAllText(Path.Combine(fixture.Home, "config.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApprovalModelOverride_StaysProcessOnly()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("Hello there."));
        var settings = Copy(
            fixture.Settings("Say hello"),
            approvalModel: "on",
            approvalModelId: "qwen3:8b",
            approvalThinking: "high");

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Completed, result.Code);
        fixture.AssertSettingsUnchanged();
        Assert.False(fixture.Reload().ApprovalModel.Enabled);
        Assert.Equal(ThinkingSelection.Default, fixture.Reload().ApprovalModel.ThinkingEffort);
    }

    [Fact]
    public async Task UnavailableThinking_PrintsANoteAndContinues()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("Hello there."));
        var settings = fixture.Settings("Say hello");
        settings = new TaskRunSettings
        {
            TaskText = settings.TaskText,
            Home = settings.Home,
            Workspace = settings.Workspace,
            Provider = settings.Provider,
            Model = settings.Model,
            Skills = settings.Skills,
            ExternalTools = settings.ExternalTools,
            Duration = settings.Duration,
            Thinking = "bogus"
        };

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Completed, result.Code);
        Assert.Contains("Thinking effort 'bogus' is not available", result.Error, StringComparison.Ordinal);
        Assert.Contains("provider default", result.Error, StringComparison.Ordinal);
        Assert.Contains("Hello there.", result.Output, StringComparison.Ordinal);
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public async Task UnknownProvider_ExitsInvalid()
    {
        using var fixture = new RunFixture();
        var client = new ScriptedRunClient(AllowReview, TextRound("unused"));
        var settings = fixture.Settings("hello");
        settings = new TaskRunSettings
        {
            TaskText = settings.TaskText,
            Home = settings.Home,
            Workspace = settings.Workspace,
            Provider = "nosuchprovider",
            Model = settings.Model
        };

        var result = await fixture.RunAsync(client, settings);

        Assert.Equal(RunExit.Invalid, result.Code);
        Assert.Contains("nosuchprovider", result.Error, StringComparison.Ordinal);
        Assert.Equal(0, client.RequestCount);
        fixture.AssertSettingsUnchanged();
    }

    [Fact]
    public void LaunchPlan_WorkLeavesAResumedPlanSession()
    {
        using var fixture = new RunFixture();
        var home = new CrystalHome(fixture.Home);
        var loaded = new DiskSettingsStore(home).Load();
        var plugins = new PluginRegistry();
        plugins.Add(new WorkspaceToolsPlugin());
        plugins.Add(new ScriptedRunPlugin(new ScriptedRunClient(AllowReview)));
        var session = CodingSession.Create(
            loaded.WithOverrides("ollama", "qwen3:8b"),
            new DiskSettingsStore(home),
            new CredentialStore(home),
            home,
            fixture.Workspace,
            new SessionFrontEnd(
                new RunLog(TextWriter.Null, showThinking: false),
                new UnattendedApprovalPrompt(),
                new UnattendedUserPrompt(),
                new UnattendedSessionChooser(),
                new UnattendedTrustPrompt()),
            plugins,
            new SessionDocument
            {
                Id = SessionStore.NewId(),
                Workspace = fixture.Workspace,
                PlanMode = true,
                Items =
                [
                    new SessionItemDocument { Kind = "message", Role = "user", Text = "hello" }
                ]
            });

        Assert.True(session.PlanMode);
        TerminalHost.ApplyLaunchMode(session, null);
        Assert.True(session.PlanMode);
        TerminalHost.ApplyLaunchMode(session, "work");
        Assert.False(session.PlanMode);
        TerminalHost.ApplyLaunchMode(session, "plan");
        Assert.True(session.PlanMode);
        try
        {
            Assert.Throws<ArgumentException>(() => TerminalHost.ApplyLaunchMode(session, "missing"));
        }
        finally
        {
            session.Close();
        }
    }

    [Fact]
    public void Exit_FailureAndBudgetOutrankDenial()
    {
        var failed = RunExit.From(TurnStopReason.Failed, operatorDenied: true);
        var limited = RunExit.From(TurnStopReason.ModelCallLimitReached, operatorDenied: true);
        var denied = RunExit.From(TurnStopReason.Completed, operatorDenied: true);
        var interrupted = RunExit.From(TurnStopReason.Interrupted, operatorDenied: true);

        var filtered = RunExit.From(TurnStopReason.ContentFiltered, operatorDenied: true);
        var truncated = RunExit.From(TurnStopReason.OutputTruncated, operatorDenied: true);

        Assert.Equal(RunExit.Failed, failed.Code);
        Assert.Equal(RunExit.Failed, filtered.Code);
        Assert.Equal("content_filtered", filtered.Status);
        Assert.Equal(RunExit.Limited, limited.Code);
        Assert.Equal(RunExit.Limited, truncated.Code);
        Assert.Equal("output_truncated", truncated.Status);
        Assert.Equal(RunExit.Denied, denied.Code);
        Assert.Equal("operator prompt denied", denied.Status);
        Assert.Equal(RunExit.Interrupted, interrupted.Code);
    }

    private static List<JsonElement> ReadEvents(string output)
    {
        var events = new List<JsonElement>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            using var document = JsonDocument.Parse(line);
            events.Add(document.RootElement.Clone());
        }

        return events;
    }

    private static TaskRunSettings WorkspaceSettings(
        RunFixture fixture,
        string workspace,
        string? workspaceTrust)
    {
        var settings = fixture.Settings("Say hello");
        return new TaskRunSettings
        {
            TaskText = settings.TaskText,
            Home = settings.Home,
            Workspace = workspace,
            Provider = settings.Provider,
            Model = settings.Model,
            Skills = settings.Skills,
            ExternalTools = settings.ExternalTools,
            Duration = settings.Duration,
            WorkspaceTrust = workspaceTrust
        };
    }

    private static TaskRunSettings Copy(
        TaskRunSettings settings,
        string? approval = null,
        bool plan = false,
        string? modelCalls = null,
        string? promptSet = null,
        string? format = null,
        bool showThinking = false,
        string? approvalModel = null,
        string? approvalProvider = null,
        string? approvalModelId = null,
        string? approvalThinking = null,
        string[]? promptAttachment = null,
        string? cards = null) =>
        new()
        {
            TaskText = settings.TaskText,
            Home = settings.Home,
            Workspace = settings.Workspace,
            Provider = settings.Provider,
            Model = settings.Model,
            Skills = settings.Skills,
            ExternalTools = settings.ExternalTools,
            Duration = settings.Duration,
            Approval = approval,
            Plan = plan,
            ModelCalls = modelCalls,
            PromptSet = promptSet,
            Format = format,
            Cards = cards,
            ShowThinking = showThinking,
            ApprovalModel = approvalModel,
            ApprovalProvider = approvalProvider,
            ApprovalModelId = approvalModelId,
            ApprovalThinking = approvalThinking,
            PromptAttachment = promptAttachment ?? []
        };

    private static ChatStreamEvent[] TextRound(string text, string? thinking = null)
    {
        var events = new List<ChatStreamEvent>();
        var textItem = 0;
        if (thinking is not null)
        {
            events.Add(new ChatReasoningTextDelta(0, 0, 0, ReasoningTextKind.Trace, thinking));
            textItem = 1;
        }

        events.Add(new ChatTextDelta(0, textItem, ChatRole.Assistant, text));
        events.Add(new ChatCandidateCompleted(0, FinishReason.Stop));
        return [.. events];
    }

    private static ChatStreamEvent[] ToolRound(string callId, string name, string arguments) =>
    [
        JsonChatToolCallDelta(0, 0, callId, name, arguments),
        new ChatCandidateCompleted(0, FinishReason.ToolCalls)
    ];

    private sealed class BrokenWriter : StringWriter
    {
        public int Attempts { get; private set; }

        public override void WriteLine(string? value)
        {
            Attempts++;
            throw new IOException("The output pipe is closed.");
        }
    }

    private sealed class RunFixture : IDisposable
    {
        private readonly string _home;
        private readonly byte[] _configBefore;

        public RunFixture()
        {
            _home = Directory.CreateTempSubdirectory("crystal-run-home-").FullName;
            Workspace = Directory.CreateTempSubdirectory("crystal-run-workspace-").FullName;
            var crystalHome = new CrystalHome(_home);
            new DiskSettingsStore(crystalHome).LoadOrCreate();
            new WorkspaceTrustStore(crystalHome).Remember(Workspace);
            _configBefore = File.ReadAllBytes(Path.Combine(_home, "config.json"));
        }

        public string Workspace { get; }

        public string Home => _home;

        public TaskRunSettings Settings(string? task) =>
            new()
            {
                TaskText = task,
                Home = _home,
                Workspace = Workspace,
                Provider = "ollama",
                Model = "qwen3:8b",
                Skills = "off",
                ExternalTools = "off",
                Duration = "60"
            };

        public async Task<(int Code, string Output, string Error)> RunAsync(
            ScriptedRunClient client,
            string task)
        {
            return await RunAsync(client, Settings(task));
        }

        public async Task<(int Code, string Output, string Error)> RunAsync(
            ScriptedRunClient client,
            TaskRunSettings settings,
            TextReader? input = null,
            bool inputRedirected = false,
            CancellationToken cancellationToken = default,
            bool colorOutput = false)
        {
            var output = new StringWriter();
            var error = new StringWriter();
            var plugins = new PluginRegistry();
            plugins.Add(new WorkspaceToolsPlugin());
            plugins.Add(new ScriptedRunPlugin(client));
            var code = await TaskRunHost.ExecuteAsync(
                settings,
                input ?? new StringReader(string.Empty),
                output,
                error,
                inputRedirected,
                plugins,
                cancellationToken,
                colorOutput);
            return (code, output.ToString(), error.ToString());
        }

        public HarnessSettings Reload() => new DiskSettingsStore(new CrystalHome(_home)).Load();

        public void AssertSettingsUnchanged()
        {
            Assert.Equal(_configBefore, File.ReadAllBytes(Path.Combine(_home, "config.json")));
        }

        public void Dispose()
        {
            Delete(_home);
            Delete(Workspace);
        }

        private static void Delete(string path)
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
    }

    private sealed class ScriptedRunClient : IStreamingChatClient
    {
        private readonly Queue<IReadOnlyList<ChatStreamEvent>> _rounds;
        private readonly string _review;

        public ScriptedRunClient(string review, params IReadOnlyList<ChatStreamEvent>[] rounds)
        {
            _review = review;
            _rounds = new Queue<IReadOnlyList<ChatStreamEvent>>(rounds);
        }

        public int RequestCount { get; private set; }

        public IReadOnlyList<string> ToolNames { get; private set; } = [];

        public string SystemText { get; private set; } = string.Empty;

        public Exception? Failure { get; init; }

        public Action? OnRequest { get; init; }

        public IAsyncEnumerable<ChatStreamEvent> StreamAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestCount++;
            OnRequest?.Invoke();
            if (Failure is not null)
            {
                throw Failure;
            }

            ToolNames = [.. request.Tools.Select(tool => tool.Name)];
            SystemText = request.Items.Count > 0 && request.Items[0] is ChatMessage system
                ? system.Text
                : string.Empty;
            var events = _rounds.Count == 0
                ? Array.Empty<ChatStreamEvent>()
                : _rounds.Dequeue();
            return EnumerateAsync(events, cancellationToken);
        }

        public Task<ChatResponse> CompleteAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new ChatResponse(
                [
                    new ChatCandidate(
                        [new ChatMessage(ChatRole.Assistant, _review)],
                        FinishReason.Stop)
                ]));
        }

        private static async IAsyncEnumerable<ChatStreamEvent> EnumerateAsync(
            IReadOnlyList<ChatStreamEvent> events,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            foreach (var streamEvent in events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return streamEvent;
                await Task.Yield();
            }
        }
    }

    private sealed class ScriptedRunPlugin : IPlugin
    {
        private readonly IStreamingChatClient _client;

        public ScriptedRunPlugin(IStreamingChatClient client)
        {
            _client = client;
        }

        public string Name => "scripted";

        public PluginContribution Contribute() =>
            new(clients: [new ScriptedRunFactory(_client)]);
    }

    private sealed class ScriptedRunFactory : IChatClientFactory
    {
        private readonly IStreamingChatClient _client;

        public ScriptedRunFactory(IStreamingChatClient client)
        {
            _client = client;
        }

        public bool CanCreate(ProviderProtocol protocol)
        {
            ArgumentNullException.ThrowIfNull(protocol);
            return protocol == ProviderProtocol.Ollama;
        }

        public IStreamingChatClient Create(HarnessSettings settings, string apiKey)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return _client;
        }
    }
}
