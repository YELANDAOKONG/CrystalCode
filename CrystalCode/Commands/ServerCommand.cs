using System.Runtime.InteropServices;

using Spectre.Console.Cli;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Launch;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Version;
using CrystalCode.Searching;
using CrystalCode.Server.Hosting;

namespace CrystalCode.Commands;

/// <summary>
/// Starts the HTTP front end for one session in a workspace. Other front
/// ends connect to it; see docs/server.md.
/// </summary>
public sealed class ServerCommand : AsyncCommand<ServerSettings>
{
    public override Task<int> ExecuteAsync(
        CommandContext context,
        ServerSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return RunAsync(settings, Console.In, Console.Out, Console.Error, PluginRegistry.CreateBuiltIn(), cancellationToken);
    }

    internal static async Task<int> RunAsync(
        ServerCommandSettings settings,
        TextReader input,
        TextWriter output,
        TextWriter error,
        PluginRegistry plugins,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        HarnessSettings harness;
        var home = CrystalHome.Resolve(settings.Home);
        try
        {
            harness = new DiskSettingsStore(home).LoadOrCreate();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            await error.WriteLineAsync("Could not read config.json  " + exception.Message);
            return 1;
        }

        if (!settings.TryResolve(harness, home, out var apiBase, out var web, out var resolveError))
        {
            await error.WriteLineAsync(resolveError);
            return 1;
        }

        var (token, generated, tokenError) = await ServerTokenSource.ResolveAsync(
            settings,
            input,
            Environment.GetEnvironmentVariable,
            cancellationToken,
            settings.DefaultAuth(harness));
        if (tokenError.Length > 0)
        {
            await error.WriteLineAsync(tokenError);
            return 1;
        }

        var configured = harness.Server;
        var options = new ServerOptions
        {
            Launch = new SessionLaunchRequest(
                settings.ToOptions(),
                Environment.CurrentDirectory,
                settings.Workspace,
                settings.Space,
                settings.Resume.IsSet,
                settings.Resume.Value)
            {
                CreateSearchBackends = SearchBackends.Create
            },
            Listen = settings.Listen ?? ServerOptions.DefaultListen,
            Socket = settings.Socket,
            ApiBase = apiBase ?? string.Empty,
            Web = web,
            TlsCertificate = settings.TlsCert,
            TlsKey = settings.TlsKey,
            Token = token,
            TokenGenerated = generated,
            AllowedHosts = Merge(configured.AllowHosts, settings.AllowHost),
            AllowedOrigins = Merge(configured.AllowOrigins, settings.AllowOrigin),
            ExposedHeaders = Merge(configured.ExposeHeaders, settings.ExposeHeader),
            AllowPrivateNetwork = configured.AllowPrivateNetwork || settings.AllowPrivateNetwork
        };
        var runtime = new ServerRuntime(
            output,
            error,
            plugins,
            BuildIdentityReader.Read(
                typeof(Program).Assembly,
                RuntimeInformation.FrameworkDescription,
                RuntimeInformation.OSDescription,
                RuntimeInformation.OSArchitecture),
            ShowGeneratedToken: !Console.IsErrorRedirected);
        if (!CrystalServer.TryCreate(options, runtime, out var server, out var createError))
        {
            await error.WriteLineAsync(createError);
            return 1;
        }

        await using (server)
        {
            using var signals = ShutdownSignals.Register(server.Shutdown);
            using var cancel = cancellationToken.Register(() => server.Shutdown(ServerStopReason.Cancelled));
            try
            {
                await server.StartAsync(cancellationToken);
            }
            catch (IOException exception)
            {
                await error.WriteLineAsync("The server could not listen  " + exception.Message);
                return 1;
            }

            // A wrapper that closes stdin ends the server with it.
            using var watching = new CancellationTokenSource();
            var watch = settings.ExitOnStdinClose && !settings.TokenStdin
                ? WatchStdinAsync(input, server, watching.Token)
                : Task.CompletedTask;
            var code = await server.RunAsync(CancellationToken.None);
            await watching.CancelAsync();
            await watch;
            return code;
        }
    }

    /// <summary>The config list first, then the command line, without repeats.</summary>
    internal static string[] Merge(IReadOnlyList<string> configured, IReadOnlyList<string> flags) =>
        [.. configured.Concat(flags).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static async Task WatchStdinAsync(TextReader input, CrystalServer server, CancellationToken cancellationToken)
    {
        try
        {
            var buffer = new char[256];
            while (await input.ReadAsync(buffer, cancellationToken) > 0)
            {
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (IOException)
        {
        }

        server.Shutdown(ServerStopReason.StdinClosed);
    }
}
