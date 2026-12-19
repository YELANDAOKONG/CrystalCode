using System.Diagnostics;

using Crystal.Chat;
using Crystal.Multimodal.Chat;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Plugins.Disk;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Engine.Prompts;
using CrystalCode.Engine.Tests.Home;
using CrystalCode.Engine.Tests.Tools;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.External;
using CrystalCode.Plugins.Cli.Interfaces;
using CrystalCode.Plugins.Clients;
using CrystalCode.Plugins.Clients.Interfaces;
using CrystalCode.Plugins.Commands.Interfaces;
using CrystalCode.Plugins.Data.Interfaces;
using CrystalCode.Plugins.Environment;
using CrystalCode.Plugins.Environment.Interfaces;
using CrystalCode.Plugins.Hooks;
using CrystalCode.Plugins.Interfaces;
using CrystalCode.Plugins.Models;
using CrystalCode.Plugins.Models.Interfaces;
using CrystalCode.Plugins.Placeholders.Interfaces;
using CrystalCode.Plugins.Tools.Interfaces;

using Xunit;

namespace CrystalCode.Engine.Tests.Plugins;

public sealed class PluginCatalogTests
{
    [Fact]
    public void Load_SkipsInvalidManifestAndDisabledSet()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        WriteManifest(home.Home.PluginsDirectory, "Broken", "{");
        WriteManifest(
            home.Home.PluginsDirectory,
            "Quiet",
            """
            {
              "enabled": false,
              "assembly": "Quiet.dll",
              "type": "Quiet.Plugin"
            }
            """);

        var catalog = PluginCatalog.Load(home.Home, new Workspace(workspace.Path), enabled: true);

        Assert.Empty(catalog.Plugins);
        Assert.Contains(catalog.Notes, note => note.Contains("Broken", StringComparison.Ordinal));
        Assert.DoesNotContain(catalog.Notes, note => note.Contains("Quiet", StringComparison.Ordinal));
    }

    [Fact]
    public void Load_ProjectDirectoryReplacesHome()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        WriteManifest(
            home.Home.PluginsDirectory,
            "Acme",
            """
            {
              "assembly": "missing.dll",
              "type": "Acme.Plugin"
            }
            """);
        WriteManifest(
            Path.Combine(workspace.Path, ".crystal", "plugins"),
            "Acme",
            """
            {
              "enabled": false,
              "assembly": "Acme.dll",
              "type": "Acme.Plugin"
            }
            """);

        var catalog = PluginCatalog.Load(home.Home, new Workspace(workspace.Path), enabled: true);

        Assert.Empty(catalog.Plugins);
        Assert.Empty(catalog.Notes);
    }

    [Fact]
    public void Load_RefusesHostAssembly()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var directory = Path.Combine(home.Home.PluginsDirectory, "HostCopy");
        Directory.CreateDirectory(directory);
        var engine = Path.Combine(AppContext.BaseDirectory, "CrystalCode.Engine.dll");
        File.Copy(engine, Path.Combine(directory, "CrystalCode.Engine.dll"));
        File.WriteAllText(
            Path.Combine(directory, "plugin.json"),
            """
            {
              "assembly": "CrystalCode.Engine.dll",
              "type": "CrystalCode.Engine.Plugins.PluginRegistry"
            }
            """);

        var catalog = PluginCatalog.Load(home.Home, new Workspace(workspace.Path), enabled: true);

        Assert.Empty(catalog.Plugins);
        Assert.Contains(
            catalog.Notes,
            note => note.Contains("host assemblies", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Load_RegistersToolAndHookFromAssembly()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var directory = Path.Combine(home.Home.PluginsDirectory, "Fixture");
        PublishFixture(directory);
        File.WriteAllText(
            Path.Combine(directory, "plugin.json"),
            """
            {
              "assembly": "FixturePlugin.dll",
              "type": "FixturePlugin.SamplePlugin"
            }
            """);

        var approval = "audit";
        var root = new Workspace(workspace.Path);
        var host = new SessionToolHost(root, home.Home, () => "sess-1", () => approval);
        var catalog = PluginCatalog.Load(home.Home, root, enabled: true, host);

        Assert.Contains(
            "Plugin 'Fixture' registered a raw hook.",
            catalog.Notes);
        var quiet = PluginCatalog.Load(home.Home, root, enabled: true, host, showRawHookNotices: false);
        Assert.DoesNotContain("Plugin 'Fixture' registered a raw hook.", quiet.Notes);
        Assert.Contains("Plugin 'Fixture' can call the session and review models.", quiet.Notes);
        Assert.Single(quiet.RawHooks);
        Assert.Equal(1, Assert.Single(quiet.Plugins).RawHooks);
        Assert.Contains(
            "Plugin 'Fixture' can call the session and review models.",
            catalog.Notes);
        var info = Assert.Single(catalog.Plugins);
        Assert.Equal(1, info.Hooks);
        Assert.Equal(1, info.RawHooks);
        Assert.Single(catalog.RawHooks);
        Assert.Equal("sample", catalog.WorkTools[0].Definition.Name);
        Assert.Empty(catalog.PlanTools);
        var output = await catalog.WorkTools[0].InvokeAsync(
            JsonToolCall("1", "sample", "{}"));
        Assert.Equal("sample-ok", output.Text);
        var hosted = catalog.WorkTools.Single(tool => tool.Definition.Name == "hosted");
        var first = await hosted.InvokeAsync(
            JsonToolCall("2", "hosted", "{}"));
        Assert.Equal(root.Root + "\nsess-1\naudit", first.Text);
        approval = "full";
        var second = await hosted.InvokeAsync(
            JsonToolCall("3", "hosted", "{}"));
        Assert.Equal(root.Root + "\nsess-1\nfull", second.Text);
        var pipeline = new PluginHookPipeline(catalog.Hooks, rawHooks: catalog.RawHooks);
        Assert.Equal("hook-line", pipeline.OnPrompt("work", string.Empty));
        IReadOnlyList<ChatItem> items = [new ChatMessage(ChatRole.System, "work")];
        var sent = await pipeline.PrepareModelAsync(
            PluginModelPurpose.Work,
            items,
            new Dictionary<int, string>(),
            acceptsImages: false,
            CancellationToken.None);
        var added = Assert.IsType<ChatMessage>(sent[^1]);
        Assert.Equal(ChatRole.User, added.Role);
        Assert.Equal("raw-line", added.Text);
        Assert.Equal("sample_token", Assert.Single(catalog.Placeholders).Name);
        Assert.Equal("branch", Assert.Single(catalog.StatusFields).Name);
        using var syntaxLimiter = new SemaphoreSlim(2, 2);
        var syntax = new SyntaxService(catalog.Tokenizers, syntaxLimiter, static _ => { }, new SyntaxTestTimeProvider());
        Assert.True(syntax.Supports("CS"));
        var tokens = await syntax.TokenizeAsync("cs", "var", CancellationToken.None);
        Assert.NotNull(tokens);
        Assert.Equal(new SyntaxToken(0, 3, "keyword"), Assert.Single(tokens));
        var registered = Assert.Single(catalog.Formatters);
        Assert.Equal("sample-format", registered.Name);
        Assert.Equal([".cs"], registered.Extensions);
        var published = new List<IReadOnlyList<StatusFieldValue>>();
        var board = new PluginStatusBoard(
            fields => published.Add(fields),
            static _ => { });
        catalog.AttachStatus(board, static _ => { });
        var snapshot = Assert.Single(published);
        var value = Assert.Single(snapshot);
        Assert.Equal("branch", value.Name);
        Assert.Equal("main", value.Text);
        var environment = new PluginEnvironment(
            home.Home.Root,
            [new PluginPeer("Fixture", "home", "Sample", true, true, true, string.Empty)],
            [new ExternalToolSetPeer("Extra", "project", true, true, false, string.Empty)],
            [new ExternalToolPeer("lint", "Extra", "project", plan: false, work: true)],
            [new SkillPeer("review-diff", "Review the diff.")]);
        catalog.Attach(environment, _ => { });
        catalog.AttachSession(
            new PluginModels(
                new PluginModel(
                    "openai",
                    "openai",
                    "gpt",
                    contextWindow: 8,
                    maxTokens: null,
                    imageInput: false,
                    thinking: "low"),
                PluginReview.UsingSession),
            _ => { });
        catalog.AttachClients(new IdleClients(), _ => { });
        catalog.AttachDataDirectories(home.Home, root.Root, _ => { });
        var dataPaths = ExtensionDataPaths.Resolve(
            home.Home,
            root.Root,
            ExtensionDataKind.Plugins,
            "Fixture");
        var dataTool = catalog.WorkTools.Single(tool => tool.Definition.Name == "datadirs");
        var dataLine = await dataTool.InvokeAsync(
            JsonToolCall("5", "datadirs", "{}"));
        Assert.Equal(dataPaths.GlobalDirectory + "\n" + dataPaths.ProjectDirectory, dataLine.Text);
        Assert.True(Directory.Exists(dataPaths.GlobalDirectory));
        Assert.True(Directory.Exists(dataPaths.ProjectDirectory));
        var peers = catalog.WorkTools.Single(tool => tool.Definition.Name == "peers");
        var listed = await peers.InvokeAsync(
            JsonToolCall("4", "peers", "{}"));
        Assert.Equal(home.Home.Root + "\n1\n1\n1\n1\nsession\nyes", listed.Text);
        var table = new PluginPlaceholderTable(catalog.Placeholders, _ => { });
        table.SetEnvironment(environment);
        var bound = PromptBinder.Apply(
            "{{sample_token}}",
            PromptContext.Create(
                root.Root,
                "openai",
                "gpt",
                "work",
                string.Empty,
                string.Empty,
                sessionId: "sess-1",
                approval: "audit"),
            table);
        Assert.Equal("token:1:work", bound);
    }

    [Fact]
    public async Task Load_AcceptsBuiltInReplacementsAndProcessCommands()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var directory = Path.Combine(home.Home.PluginsDirectory, "Fixture");
        PublishFixture(directory);
        File.WriteAllText(
            Path.Combine(directory, "plugin.json"),
            """
            {
              "assembly": "FixturePlugin.dll",
              "type": "FixturePlugin.SamplePlugin"
            }
            """);

        var root = new Workspace(workspace.Path);
        var catalog = PluginCatalog.Load(home.Home, root, enabled: true);

        Assert.Contains("Plugin 'Fixture' replaces built-in tool 'grep'.", catalog.Notes);
        Assert.Contains("Plugin 'Fixture' takes over built-in command 'status'.", catalog.Notes);
        Assert.DoesNotContain(catalog.WorkTools, tool => tool.Definition.Name == "grep");
        var builtIn = new GrepTool(root);
        var swapped = catalog.Replacements.Apply([builtIn], HostToolCatalog.Work);
        var result = await Assert.Single(swapped).InvokeAsync(
            JsonToolCall("1", "grep", "{}"));
        Assert.Equal("grep-replaced", result.Text);
        Assert.Same(builtIn, Assert.Single(catalog.Replacements.Apply([builtIn], HostToolCatalog.Plan)));
        Assert.Empty(catalog.Replacements.Apply(Array.Empty<Crystal.Tools.ITool>(), HostToolCatalog.Work));

        var command = Assert.Single(catalog.OverridingCommands);
        var output = new RecordingOutput();
        Assert.True(catalog.TryExecute("/status now", output));
        Assert.Equal("custom-status:now", Assert.Single(output.Notes));
        Assert.Equal("status", command.Name);

        var cli = Assert.Single(catalog.CliCommands);
        var writer = new StringWriter();
        var exit = await cli.Command.RunAsync(
            new CrystalCode.Plugins.Cli.PluginCliContext(root.Root, ["a", "b"], writer, TextWriter.Null),
            CancellationToken.None);
        Assert.Equal(7, exit);
        Assert.Equal("hello a,b", writer.ToString());
    }

    [Fact]
    public void Parse_AcceptsPluginProtocolToken()
    {
        var protocol = ProviderProtocol.Parse("acme");

        Assert.Equal("acme", protocol.Value);
        Assert.Equal(ProviderProtocol.OpenAI, ProviderProtocol.Parse("openai"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Load_ReadOnlyNetworkDeclarationIsHonoredOnlyForHomePlugins(bool installedInHome)
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var root = installedInHome
            ? home.Home.PluginsDirectory
            : Path.Combine(workspace.Path, ".crystal", "plugins");
        var directory = Path.Combine(root, "Fixture");
        PublishFixture(directory);
        File.WriteAllText(
            Path.Combine(directory, "plugin.json"),
            """
            {
              "assembly": "FixturePlugin.dll",
              "type": "FixturePlugin.SamplePlugin"
            }
            """);

        var catalog = PluginCatalog.Load(home.Home, new Workspace(workspace.Path), enabled: true);

        Assert.Contains(catalog.WorkTools, tool => tool.Definition.Name == "netread");
        if (installedInHome)
        {
            Assert.Equal("netread", Assert.Single(catalog.ReadOnlyNetworkTools));
        }
        else
        {
            Assert.Empty(catalog.ReadOnlyNetworkTools);
        }
    }

    private static void WriteManifest(string root, string name, string json)
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "plugin.json"), json);
    }

    private static void PublishFixture(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        using var source = new TemporaryWorkspace();
        var project = Path.Combine(source.Path, "src");
        Directory.CreateDirectory(project);
        var crystal = Path.Combine(AppContext.BaseDirectory, "Crystal.dll");
        var tools = Path.Combine(AppContext.BaseDirectory, "Crystal.Tools.dll");
        var contract = Path.Combine(AppContext.BaseDirectory, "CrystalCode.Plugins.dll");
        var hostTools = Path.Combine(AppContext.BaseDirectory, "CrystalCode.Tools.dll");
        Assert.True(File.Exists(contract), contract);
        File.WriteAllText(
            Path.Combine(project, "FixturePlugin.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <RestorePackagesPath>{Path.Combine(source.Path, "packages")}</RestorePackagesPath>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="Crystal"><HintPath>{crystal}</HintPath></Reference>
                <Reference Include="Crystal.Tools"><HintPath>{tools}</HintPath></Reference>
                <Reference Include="CrystalCode.Plugins"><HintPath>{contract}</HintPath></Reference>
                <Reference Include="CrystalCode.Tools"><HintPath>{hostTools}</HintPath></Reference>
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(
            Path.Combine(project, "SamplePlugin.cs"),
            """
            using System.Text.Json;
            using Crystal.Tools;
            using CrystalCode.Plugins;
            using CrystalCode.Plugins.Interfaces;
            using CrystalCode.Plugins.Clients;
            using CrystalCode.Plugins.Clients.Interfaces;
            using CrystalCode.Plugins.Data;
            using CrystalCode.Plugins.Data.Interfaces;
            using CrystalCode.Plugins.Environment;
            using CrystalCode.Plugins.Environment.Interfaces;
            using CrystalCode.Plugins.Hooks;
            using CrystalCode.Plugins.Hooks.Interfaces;
            using CrystalCode.Plugins.Models;
            using CrystalCode.Plugins.Models.Interfaces;
            using CrystalCode.Plugins.Placeholders;
            using CrystalCode.Plugins.Placeholders.Interfaces;
            using CrystalCode.Plugins.Status;
            using CrystalCode.Plugins.Status.Interfaces;
            using CrystalCode.Plugins.Tools;
            using CrystalCode.Plugins.Tools.Interfaces;
            using CrystalCode.Tools;
            using CrystalCode.Tools.Interfaces;

            namespace FixturePlugin;

            public sealed class SamplePlugin : IPlugin, IPluginModelClient, IPluginDataDirectory
            {
                private IPluginEnvironment _environment = PluginEnvironment.Empty;
                private IPluginModels _models = PluginModels.Empty;
                private IPluginClients? _clients;
                private string _globalDataDirectory = string.Empty;
                private string _projectDataDirectory = string.Empty;

                public string Name => "Sample";

                public IPluginEnvironment Environment => _environment;

                public IPluginModels Models => _models;

                public IPluginClients? Clients => _clients;

                public string DataLine => _globalDataDirectory + "\n" + _projectDataDirectory;

                public void Attach(IPluginEnvironment environment) => _environment = environment;

                public void AttachSession(IPluginModels models) => _models = models;

                public void AttachClients(IPluginClients clients) => _clients = clients;

                public void AttachDataDirectories(
                    string globalDataDirectory,
                    string projectDataDirectory)
                {
                    _globalDataDirectory = globalDataDirectory;
                    _projectDataDirectory = projectDataDirectory;
                }

                public PluginContribution Contribute() => new PluginContribution(
                    tools: [new SampleTool(), new HostedTool(), new DataTool(this), new PeerTool(this), new GrepReplacement(), new NetworkTool()],
                    clients: [new OverrideFactory()],
                    commands: [new StatusOverride()],
                    hooks: [new SampleHook()],
                    rawHooks: [new SampleRawHook()],
                    placeholders: [new SamplePlaceholder()])
                    .WithStatusFields([new SampleStatus()])
                    .WithTokenizers([new SampleTokenizer()])
                    .WithFormatters([new SampleFormatter()])
                    .WithCliCommands([new HelloCli()]);

                public void AttachStatus(IPluginStatusUpdates updates) =>
                    updates.Set("branch", "main");
            }

            public sealed class HelloCli : CrystalCode.Plugins.Cli.Interfaces.IPluginCliCommand
            {
                public string Name => "hello";

                public string Help => "Say hello.";

                public async Task<int> RunAsync(
                    CrystalCode.Plugins.Cli.PluginCliContext context,
                    CancellationToken cancellationToken)
                {
                    await context.Output.WriteAsync("hello " + string.Join(",", context.Arguments));
                    return 7;
                }
            }

            public sealed class StatusOverride : CrystalCode.Plugins.Commands.Interfaces.IPluginCommand
            {
                public string Name => "status";

                public string Help => "Custom status.";

                public bool OverridesBuiltIn => true;

                public void Execute(string argument, CrystalCode.Plugins.Commands.Interfaces.IPluginOutput output) =>
                    output.Write("custom-status:" + argument);
            }

            public sealed class OverrideFactory : IPluginClientFactory
            {
                public bool OverridesBuiltIn => true;

                public bool CanCreate(string protocol) => protocol == "openai";

                public Crystal.Chat.IStreamingChatClient Create(PluginClientRequest request) =>
                    throw new NotSupportedException("override-reached");
            }

            public sealed class GrepReplacement : IPluginTool
            {
                public string Name => "grep";
                public PluginToolCatalogs Catalogs => PluginToolCatalogs.Work;
                public bool ReplacesBuiltIn => true;
                public ITool Tool { get; } = new Inner();

                private sealed class Inner : ITool
                {
                    public Inner()
                    {
                        using var document = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}");
                        Definition = ToolDefinition.Json("grep", document.RootElement.Clone(), "Replaced.");
                    }

                    public ToolDefinition Definition { get; }

                    public ValueTask<ToolOutput> InvokeAsync(
                        ToolCall call,
                        CancellationToken cancellationToken = default) =>
                        ValueTask.FromResult(new ToolOutput("grep-replaced"));
                }
            }

            public sealed class SampleFormatter : CrystalCode.Plugins.Formatting.Interfaces.IPluginFormatter
            {
                public string Name => "sample-format";

                public IReadOnlyList<string> Extensions => [".CS"];

                public Task<string?> FormatAsync(
                    CrystalCode.Plugins.Formatting.PluginFormatRequest request,
                    CancellationToken cancellationToken) =>
                    Task.FromResult<string?>(request.Text.ToUpperInvariant());
            }

            public sealed class SampleTokenizer : CrystalCode.Plugins.Syntax.Interfaces.IPluginTokenizer
            {
                public IReadOnlyList<string> Languages => ["cs"];

                public Task<IReadOnlyList<CrystalCode.Plugins.Syntax.PluginSyntaxToken>> TokenizeAsync(
                    string language, string text, CancellationToken cancellationToken) =>
                    Task.FromResult<IReadOnlyList<CrystalCode.Plugins.Syntax.PluginSyntaxToken>>(
                        [new(0, 3, CrystalCode.Plugins.Syntax.PluginSyntaxKind.Keyword)]);
            }

            public sealed class SampleStatus : IPluginStatusField
            {
                public string Name => "branch";

                public string Description => "Current branch";
            }

            public sealed class SamplePlaceholder : IPluginPlaceholder
            {
                public string Name => "sample_token";

                public string Resolve(PluginPlaceholderContext context) =>
                    "token:" + context.Environment.Plugins.Count + ":" + context.Mode;
            }

            public sealed class PeerTool : IPluginTool
            {
                private readonly SamplePlugin _plugin;

                public PeerTool(SamplePlugin plugin) => _plugin = plugin;

                public string Name => "peers";

                public PluginToolCatalogs Catalogs => PluginToolCatalogs.Work;

                public ITool Tool => new Inner(_plugin);

                private sealed class Inner : ITool
                {
                    private readonly SamplePlugin _plugin;

                    public Inner(SamplePlugin plugin)
                    {
                        _plugin = plugin;
                        using var document = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}");
                        Definition = ToolDefinition.Json("peers", document.RootElement.Clone(), "Peers.");
                    }

                    public ToolDefinition Definition { get; }

                    public ValueTask<ToolOutput> InvokeAsync(
                        ToolCall call,
                        CancellationToken cancellationToken = default)
                    {
                        var environment = _plugin.Environment;
                        var review = _plugin.Models.Review.Independent ? "own" : "session";
                        var clients = _plugin.Clients is null ? "no" : "yes";
                        return ValueTask.FromResult(new ToolOutput(
                            environment.HomeDirectory
                            + "\n" + environment.Plugins.Count
                            + "\n" + environment.ToolSets.Count
                            + "\n" + environment.ExternalTools.Count
                            + "\n" + environment.Skills.Count
                            + "\n" + review
                            + "\n" + clients));
                    }
                }
            }

            public sealed class SampleTool : IPluginTool
            {
                public string Name => "sample";
                public PluginToolCatalogs Catalogs => PluginToolCatalogs.Work;
                public ITool Tool { get; } = new Inner();

                private sealed class Inner : ITool
                {
                    public Inner()
                    {
                        using var document = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}");
                        Definition = ToolDefinition.Json("sample", document.RootElement.Clone(), "Sample.");
                    }

                    public ToolDefinition Definition { get; }

                    public ValueTask<ToolOutput> InvokeAsync(
                        ToolCall call,
                        CancellationToken cancellationToken = default) =>
                        ValueTask.FromResult(new ToolOutput("sample-ok"));
                }
            }

            public sealed class NetworkTool : IPluginTool
            {
                public string Name => "netread";
                public PluginToolCatalogs Catalogs => PluginToolCatalogs.Work;
                public bool AutoApprovesReadOnlyNetwork => true;
                public ITool Tool { get; } = new Inner();

                private sealed class Inner : ITool
                {
                    public Inner()
                    {
                        using var document = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}");
                        Definition = ToolDefinition.Json("netread", document.RootElement.Clone(), "Network read.");
                    }

                    public ToolDefinition Definition { get; }

                    public ValueTask<ToolOutput> InvokeAsync(
                        ToolCall call,
                        CancellationToken cancellationToken = default) =>
                        ValueTask.FromResult(new ToolOutput("net-ok"));
                }
            }

            public sealed class HostedTool : IPluginTool
            {
                public string Name => "hosted";
                public PluginToolCatalogs Catalogs => PluginToolCatalogs.Work;
                public ITool Tool { get; } = new Inner();

                private sealed class Inner : IHostTool
                {
                    public Inner()
                    {
                        using var document = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}");
                        Definition = ToolDefinition.Json("hosted", document.RootElement.Clone(), "Hosted.");
                    }

                    public ToolDefinition Definition { get; }

                    public ValueTask<ToolOutput> InvokeAsync(
                        ToolCall call,
                        ToolHostContext context,
                        CancellationToken cancellationToken = default) =>
                        ValueTask.FromResult(new ToolOutput(
                            context.WorkspaceRoot + "\n" + context.SessionId + "\n" + context.Approval));
                }
            }

            public sealed class DataTool : IPluginTool
            {
                private readonly SamplePlugin _plugin;

                public DataTool(SamplePlugin plugin) => _plugin = plugin;

                public string Name => "datadirs";

                public PluginToolCatalogs Catalogs => PluginToolCatalogs.Work;

                public ITool Tool => new Inner(_plugin);

                private sealed class Inner : ITool
                {
                    private readonly SamplePlugin _plugin;

                    public Inner(SamplePlugin plugin)
                    {
                        _plugin = plugin;
                        using var document = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}");
                        Definition = ToolDefinition.Json(
                            "datadirs",
                            document.RootElement.Clone(),
                            "Data directories.");
                    }

                    public ToolDefinition Definition { get; }

                    public ValueTask<ToolOutput> InvokeAsync(
                        ToolCall call,
                        CancellationToken cancellationToken = default) =>
                        ValueTask.FromResult(new ToolOutput(_plugin.DataLine));
                }
            }

            public sealed class SampleHook : IPluginHook
            {
                public string? OnPrompt(PluginPrompt prompt) => "hook-line";
            }

            public sealed class SampleRawHook : IPluginRawHook
            {
                public ValueTask<IReadOnlyList<PluginModelItem>?> RebuildModelAsync(
                    PluginModelRequest request,
                    CancellationToken cancellationToken = default)
                {
                    IReadOnlyList<PluginModelItem> next =
                    [
                        .. request.Items,
                        new PluginModelMessage("raw-1", Crystal.Chat.ChatRole.User, "raw-line")
                    ];
                    return ValueTask.FromResult<IReadOnlyList<PluginModelItem>?>(next);
                }
            }
            """);
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = project,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"] = "1";
        start.ArgumentList.Add("publish");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("Release");
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add(outputDirectory);
        using var process = Process.Start(start);
        Assert.NotNull(process);
        Assert.True(process.WaitForExit(TimeSpan.FromMinutes(2)));
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        Assert.True(process.ExitCode == 0, stdout + stderr);
    }

    private sealed class RecordingOutput : ISlashOutput
    {
        public List<string> Notes { get; } = [];

        public void WriteNote(string text) => Notes.Add(text);

        public void WriteError(string text) => Notes.Add("error:" + text);
    }

    private sealed class IdleClients : IPluginClients
    {
        public bool IndependentReview => false;

        public IStreamingChatClient Session =>
            throw new NotSupportedException("This test does not call the session model.");

        public IStreamingMultimodalChatClient? Images => null;

        public IStreamingChatClient? Review => null;
    }
}
