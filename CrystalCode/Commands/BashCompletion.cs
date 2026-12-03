using System.Reflection;
using System.Text.Json;

using Spectre.Console.Cli;

using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Mcp;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Prompts;
using CrystalCode.Engine.Skills;
using CrystalCode.Engine.Tools.External;

namespace CrystalCode.Commands;

internal static class BashCompletion
{
    private static readonly IReadOnlyDictionary<string, Type> SettingsByCommand =
        new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            [""] = typeof(RunSettings),
            ["run"] = typeof(TaskRunSettings),
            ["space"] = typeof(SpaceSettings),
            ["server"] = typeof(ServerSettings),
            ["web"] = typeof(WebSettings),
            ["bridge"] = typeof(BridgeSettings),
            ["sessions convert"] = typeof(SessionConvertSettings),
            ["plugins"] = typeof(ExtensionSettings),
            ["plugins list"] = typeof(ExtensionSettings),
            ["tools"] = typeof(ExtensionSettings),
            ["tools list"] = typeof(ExtensionSettings),
            ["mcp"] = typeof(ExtensionSettings),
            ["mcp list"] = typeof(ExtensionSettings),
            ["skills"] = typeof(SkillsSettings),
            ["promptsets"] = typeof(PromptSetCommandSettings),
            ["prompt-attachments"] = typeof(PromptAttachmentCommandSettings),
            ["plugins show"] = typeof(NamedExtensionSettings),
            ["plugins enable"] = typeof(NamedExtensionSettings),
            ["plugins disable"] = typeof(NamedExtensionSettings),
            ["tools list"] = typeof(ExtensionSettings),
            ["tools show"] = typeof(NamedExtensionSettings),
            ["tools enable"] = typeof(NamedExtensionSettings),
            ["tools disable"] = typeof(NamedExtensionSettings),
            ["mcp list"] = typeof(ExtensionSettings),
            ["mcp show"] = typeof(NamedMcpSettings),
            ["mcp enable"] = typeof(NamedMcpSettings),
            ["mcp disable"] = typeof(NamedMcpSettings),
            ["skills list"] = typeof(SkillsSettings),
            ["skills show"] = typeof(NamedSkillSettings),
            ["promptsets list"] = typeof(PromptSetCommandSettings),
            ["promptsets show"] = typeof(NamedPromptSetCommandSettings),
            ["promptsets enable"] = typeof(NamedPromptSetCommandSettings),
            ["promptsets disable"] = typeof(NamedPromptSetCommandSettings),
            ["prompt-attachments list"] = typeof(PromptAttachmentCommandSettings),
            ["prompt-attachments show"] = typeof(NamedPromptAttachmentCommandSettings),
            ["prompt-attachments enable"] = typeof(NamedPromptAttachmentCommandSettings),
            ["prompt-attachments disable"] = typeof(NamedPromptAttachmentCommandSettings),
            ["login"] = typeof(AccountSettings),
            ["logout"] = typeof(AccountSettings),
            ["version"] = typeof(VersionSettings)
        };

    private static readonly IReadOnlyDictionary<string, string[]> Commands =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [""] = ["run", "space", "server", "web", "bridge", "sessions", "plugins", "tools", "mcp", "skills", "promptsets", "prompt-attachments", "login", "logout", "version"],
            ["sessions"] = ["convert"],
            ["plugins"] = ["list", "show", "enable", "disable"],
            ["tools"] = ["list", "show", "enable", "disable"],
            ["mcp"] = ["list", "show", "enable", "disable"],
            ["skills"] = ["list", "show"],
            ["promptsets"] = ["list", "show", "enable", "disable"],
            ["prompt-attachments"] = ["list", "show", "enable", "disable"]
        };

    public static int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var line = Environment.GetEnvironmentVariable("COMP_LINE");
        var pointText = Environment.GetEnvironmentVariable("COMP_POINT");
        if (string.IsNullOrEmpty(line) || !int.TryParse(pointText, out var point))
        {
            return 0;
        }

        var candidates = CompleteLine(line, point);
        foreach (var candidate in candidates)
        {
            Console.Out.WriteLine(candidate);
        }

        return 0;
    }

    internal static IReadOnlyList<string> CompleteLine(string line, int point)
    {
        ArgumentNullException.ThrowIfNull(line);
        point = Math.Clamp(point, 0, line.Length);
        var tokens = Tokenize(line[..point]);
        if (tokens.Count == 0)
        {
            return [];
        }

        var current = tokens[^1];
        var preceding = tokens.Take(tokens.Count - 1).Skip(1).ToArray();
        return Complete(preceding, current);
    }

    private static IReadOnlyList<string> Complete(IReadOnlyList<string> preceding, string current)
    {
        var commandPath = CommandPath(preceding);
        var home = ResolveHome(preceding);
        var workspace = ResolveWorkspace(preceding);

        var equalsIndex = current.IndexOf('=');
        if (equalsIndex > 0)
        {
            var option = current[..equalsIndex];
            var valuePrefix = current[(equalsIndex + 1)..];
            if (HasValue(commandPath, option))
            {
                return ValueCandidates(commandPath, option, preceding, valuePrefix, home, workspace)
                    .Select(value => option + "=" + value)
                    .ToArray();
            }
        }

        if (preceding.Count > 0 && TryGetValueOption(commandPath, preceding, out var valueOption))
        {
            return ValueCandidates(commandPath, valueOption, preceding, current, home, workspace);
        }

        if (current.StartsWith('-', StringComparison.Ordinal))
        {
            return OptionNames(commandPath)
                .Where(option => option.StartsWith(current, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .ToArray();
        }

        if (Commands.TryGetValue(commandPath, out var commands))
        {
            return commands.Where(command => command.StartsWith(current, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .ToArray();
        }

        return ArgumentCandidates(commandPath, home, workspace)
            .Where(value => value.StartsWith(current, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<string> ValueCandidates(
        string commandPath,
        string option,
        IReadOnlyList<string> words,
        string current,
        CrystalHome home,
        string workspace)
    {
        var name = option.TrimStart('-');
        var options = EnumCandidates(commandPath, option);
        if (options.Count > 0)
        {
            return Filter(options, current);
        }

        if (name is "provider" or "p" or "approval-provider" or "extended-approval-provider"
            or "compaction-provider" or "topic-provider" or "pursue-provider"
            or "pursue-compaction-provider" or "image-provider" or "audio-provider"
            or "video-provider" or "document-provider")
        {
            var catalog = LoadCatalog(home);
            return Filter(catalog.Providers.Keys, current);
        }

        if (name is "model" or "m" or "approval-model-id" or "extended-approval-model-id"
            or "compaction-model-id" or "topic-model-id" or "pursue-model-id"
            or "pursue-compaction-model-id" or "image-model-id" or "audio-model-id"
            or "video-model-id" or "document-model-id")
        {
            var providerOption = ProviderOptionFor(name);
            var provider = FindOptionValue(words, providerOption) ?? DefaultProvider(home);
            var catalog = LoadCatalog(home);
            try
            {
                return Filter(catalog.GetModelNames(new ProviderName(provider)), current);
            }
            catch (ArgumentException)
            {
                return [];
            }
            catch (KeyNotFoundException)
            {
                return [];
            }
        }

        if (name == "mode")
        {
            return Filter(["plan", "work", .. ModeNames(home, workspace)], current);
        }

        if (name == "prompt-set")
        {
            return Filter(PromptSetInventory.List(home).Where(static entry => entry.Error.Length == 0).Select(static entry => entry.DirectoryName), current);
        }

        if (name == "prompt-attachment")
        {
            return Filter(PromptAttachmentInventory.List(home, workspace).Where(static entry => entry.Error.Length == 0).Select(static entry => entry.DirectoryName), current);
        }

        if (name == "approval")
        {
            return Filter(["plan", "default", "edit", "review", "audit", "full"], current);
        }

        var modelValues = ModelValueCandidates(name, words, home);
        if (modelValues is not null)
        {
            return Filter(modelValues, current);
        }

        if (name is "format")
        {
            string[] formats = commandPath is "run" or "" ? ["default", "rich", "json"] : ["text"];
            return Filter(formats, current);
        }

        if (name is "source")
        {
            return Filter(["home", "project"], current);
        }

        if (name is "theme")
        {
            return Filter(["default", "dark", "light", .. SafeFiles(home.ThemesDirectory, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>()], current);
        }

        if (name == "resume")
        {
            return Filter(SessionIds(home), current);
        }

        if (name is "home" or "workspace" or "allow-read" or "allow-write" or "path" or "tls-cert" or "tls-key" or "socket" or "token-file" or "debug")
        {
            return Filter(PathCandidates(current, directoriesOnly: false), current);
        }

        return [];
    }

    private static IReadOnlyList<string> ArgumentCandidates(string commandPath, CrystalHome home, string workspace)
    {
        return commandPath switch
        {
            "login" or "logout" => ProviderNames(home),
            "plugins show" or "plugins enable" or "plugins disable" => PluginInventory.List(home, workspace).Where(static item => item.Error.Length == 0).Select(static item => item.DirectoryName).ToArray(),
            "tools show" or "tools enable" or "tools disable" => ToolSetInventory.List(home, workspace).Where(static item => item.Error.Length == 0).Select(static item => item.DirectoryName).ToArray(),
            "mcp show" or "mcp enable" or "mcp disable" => McpNames(home, workspace),
            "skills show" => SkillNames(home, workspace),
            "promptsets show" or "promptsets enable" or "promptsets disable" => PromptSetInventory.List(home).Where(static entry => entry.Error.Length == 0).Select(static entry => entry.DirectoryName).ToArray(),
            "prompt-attachments show" or "prompt-attachments enable" or "prompt-attachments disable" => PromptAttachmentInventory.List(home, workspace).Where(static entry => entry.Error.Length == 0).Select(static entry => entry.DirectoryName).ToArray(),
            "run" or "space" or "server" or "web" or "bridge" => PathCandidates(string.Empty, directoriesOnly: true),
            _ => []
        };
    }

    private static IReadOnlyList<string> OptionNames(string commandPath)
    {
        var type = SettingsByCommand.TryGetValue(commandPath, out var exact)
            ? exact
            : commandPath.Split(' ').Length == 1
                ? SettingsByCommand.GetValueOrDefault(commandPath)
                : null;
        if (type is null)
        {
            return [];
        }

        return type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .SelectMany(static property => property.GetCustomAttributes<CommandOptionAttribute>())
            .Where(static attribute => !attribute.IsHidden)
            .SelectMany(OptionSpellings)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<string> EnumCandidates(string commandPath, string option)
    {
        var optionName = option.TrimStart('-');
        var attribute = OptionAttributes(commandPath)
            .FirstOrDefault(candidate => candidate.LongNames.Contains(optionName, StringComparer.Ordinal)
                || candidate.ShortNames.Contains(optionName, StringComparer.Ordinal));
        if (attribute?.ValueName is not { } valueName || !valueName.Contains('|', StringComparison.Ordinal))
        {
            return [];
        }

        return valueName.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static bool TryGetValueOption(string commandPath, IReadOnlyList<string> words, out string option)
    {
        option = string.Empty;
        if (words.Count == 0)
        {
            return false;
        }

        var last = words[^1];
        if (!last.StartsWith('-', StringComparison.Ordinal))
        {
            return false;
        }

        option = last;
        return HasValue(commandPath, option);
    }

    private static bool HasValue(string commandPath, string option)
    {
        return OptionAttributes(commandPath)
            .Any(attribute => OptionSpellings(attribute).Contains(option, StringComparer.Ordinal)
                && attribute.ValueName is not null);
    }

    private static IEnumerable<CommandOptionAttribute> OptionAttributes(string commandPath)
    {
        var type = SettingsByCommand.GetValueOrDefault(commandPath);
        return type is null
            ? []
            : type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .SelectMany(static property => property.GetCustomAttributes<CommandOptionAttribute>());
    }

    private static IEnumerable<string> OptionSpellings(CommandOptionAttribute attribute)
    {
        foreach (var name in attribute.LongNames)
        {
            yield return "--" + name;
        }

        foreach (var name in attribute.ShortNames)
        {
            yield return "-" + name;
        }
    }

    private static string? FindOptionValue(IReadOnlyList<string> words, string option)
    {
        for (var index = words.Count - 1; index >= 0; index--)
        {
            if (words[index] == option && index + 1 < words.Count)
            {
                return words[index + 1];
            }
        }

        return null;
    }

    private static string ProviderOptionFor(string option) => option switch
    {
        "model" or "m" => "--provider",
        "approval-model-id" => "--approval-provider",
        "extended-approval-model-id" => "--extended-approval-provider",
        "compaction-model-id" => "--compaction-provider",
        "topic-model-id" => "--topic-provider",
        "pursue-model-id" => "--pursue-provider",
        "pursue-compaction-model-id" => "--pursue-compaction-provider",
        "image-model-id" => "--image-provider",
        "audio-model-id" => "--audio-provider",
        "video-model-id" => "--video-provider",
        "document-model-id" => "--document-provider",
        _ => "--provider"
    };

    private static ProviderCatalog LoadCatalog(CrystalHome home)
    {
        try
        {
            if (File.Exists(home.ConfigPath))
            {
                return new DiskSettingsStore(home).Load().Catalog;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            return HostDefaults.CreateCatalog();
        }

        return HostDefaults.CreateCatalog();
    }

    private static string DefaultProvider(CrystalHome home)
    {
        try
        {
            return File.Exists(home.ConfigPath)
                ? new DiskSettingsStore(home).Load().Provider.Value
                : HostDefaults.GetDefaultSelection().Provider.Value;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            return string.Empty;
        }
    }

    private static IEnumerable<string>? ModelValueCandidates(string option, IReadOnlyList<string> words, CrystalHome home)
    {
        var suffix = option switch
        {
            "thinking" or "approval-thinking" or "extended-approval-thinking" or "compaction-thinking"
                or "topic-thinking" or "pursue-thinking" or "pursue-compaction-thinking"
                or "image-thinking" or "audio-thinking" or "video-thinking" or "document-thinking" => "thinking",
            "context" or "approval-context" or "extended-approval-context" or "compaction-context"
                or "topic-context" or "pursue-context" or "pursue-compaction-context"
                or "image-context" or "audio-context" or "video-context" or "document-context" => "context",
            "tier" or "approval-tier" or "extended-approval-tier" or "compaction-tier"
                or "topic-tier" or "pursue-tier" or "pursue-compaction-tier"
                or "image-tier" or "audio-tier" or "video-tier" or "document-tier" => "tier",
            "speed" or "approval-speed" or "extended-approval-speed" or "compaction-speed"
                or "topic-speed" or "pursue-speed" or "pursue-compaction-speed"
                or "image-speed" or "audio-speed" or "video-speed" or "document-speed" => "speed",
            _ => null
        };
        if (suffix is null)
        {
            return null;
        }

        var stem = option[..^suffix.Length].TrimEnd('-');
        var providerOption = stem.Length == 0 ? "--provider" : "--" + stem + "-provider";
        var modelOption = stem switch
        {
            "" => "--model",
            "approval" => "--approval-model-id",
            "extended-approval" => "--extended-approval-model-id",
            "compaction" => "--compaction-model-id",
            "topic" => "--topic-model-id",
            "pursue" => "--pursue-model-id",
            "pursue-compaction" => "--pursue-compaction-model-id",
            "image" => "--image-model-id",
            "audio" => "--audio-model-id",
            "video" => "--video-model-id",
            "document" => "--document-model-id",
            _ => "--model"
        };
        var configured = TryLoadSettings(home);
        var explicitProvider = FindOptionValue(words, providerOption);
        var provider = explicitProvider ?? configured?.Provider.Value ?? DefaultProvider(home);
        var modelName = FindOptionValue(words, modelOption);
        if (modelName is null && (explicitProvider is null || explicitProvider == configured?.Provider.Value))
        {
            modelName = configured?.Model;
        }

        var catalog = LoadCatalog(home);
        if (modelName is null)
        {
            try
            {
                modelName = catalog.GetModelNames(new ProviderName(provider)).FirstOrDefault();
            }
            catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
            {
                return [];
            }
        }

        if (modelName is null)
        {
            return [];
        }

        try
        {
            var model = catalog.GetModel(new ProviderName(provider), modelName);
            return suffix switch
            {
                "thinking" => model.Thinking
                    ? ["default", "off", .. model.ThinkingEfforts]
                    : ["default", "off"],
                "context" => model.ContextWindows.Select(ContextLabel),
                "tier" => model.ServiceTiers,
                "speed" => model.Speeds,
                _ => []
            };
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return [];
        }
    }

    private static string ContextLabel(int window) => window switch
    {
        _ when window % 1_000_000 == 0 => (window / 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture) + "m",
        _ when window % 1_000 == 0 => (window / 1_000).ToString(System.Globalization.CultureInfo.InvariantCulture) + "k",
        _ => window.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };

    private static HarnessSettings? TryLoadSettings(CrystalHome home)
    {
        try
        {
            return File.Exists(home.ConfigPath) ? new DiskSettingsStore(home).Load() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static string? FindOptionValue(IReadOnlyList<string> words, string option, string? fallback)
    {
        for (var index = words.Count - 1; index >= 0; index--)
        {
            if (words[index] == option && index + 1 < words.Count)
            {
                return words[index + 1];
            }
        }

        return fallback;
    }

    private static IReadOnlyList<string> ProviderNames(CrystalHome home) =>
        AccountSignIn.List(LoadCatalog(home)).Select(static provider => provider.Name.Value).ToArray();

    private static string[] ModeNames(CrystalHome home, string workspace)
    {
        var paths = new[] { Path.Combine(home.Root, "modes"), Path.Combine(workspace, ".crystal", "modes") };
        return paths.SelectMany(SafeDirectories)
            .Select(EnabledModeName)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string? EnabledModeName(string directory)
    {
        var name = Path.GetFileName(directory);
        if (name.Equals("plan", StringComparison.OrdinalIgnoreCase)
            || name.Equals("work", StringComparison.OrdinalIgnoreCase)
            || name.Equals("default", StringComparison.OrdinalIgnoreCase)
            || !ExternalToolNames.IsDirectoryName(name)
            || new DirectoryInfo(directory).LinkTarget is not null)
        {
            return null;
        }

        try
        {
            var manifestPath = Path.Combine(directory, "mode.json");
            if (!File.Exists(manifestPath))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            return document.RootElement.TryGetProperty("enabled", out var enabled)
                && enabled.ValueKind == JsonValueKind.True
                ? name
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string[] SessionIds(CrystalHome home) =>
        SafeFiles(home.SessionsDirectory, "*.json").Select(Path.GetFileNameWithoutExtension)
            .Where(static id => id is not null).Select(static id => id!).ToArray();

    private static string[] McpNames(CrystalHome home, string workspace) =>
        McpInventory.List(home, workspace)
            .Where(static entry => entry.Error.Length == 0)
            .Select(static entry => entry.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static string[] SkillNames(CrystalHome home, string workspace) =>
        SkillDiscovery.Create(home).Collect(workspace).Items.Select(static item => item.Name).ToArray();

    private static IReadOnlyList<string> PathCandidates(string input, bool directoriesOnly)
    {
        try
        {
            var expanded = input.StartsWith("~/", StringComparison.Ordinal)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), input[2..])
                : input;
            var directory = Path.GetDirectoryName(expanded);
            var namePrefix = Path.GetFileName(expanded);
            var root = string.IsNullOrEmpty(directory) ? Environment.CurrentDirectory : Path.GetFullPath(directory);
            var entries = Directory.EnumerateFileSystemEntries(root)
                .Where(path => Path.GetFileName(path).StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                .Where(path => !directoriesOnly || Directory.Exists(path))
                .Select(path => string.IsNullOrEmpty(directory)
                    ? Path.GetFileName(path)
                    : Path.Combine(directory, Path.GetFileName(path)))
                .ToArray();
            return entries;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    private static string CommandPath(IReadOnlyList<string> words)
    {
        var path = new List<string>();
        foreach (var word in words)
        {
            if (word.StartsWith('-', StringComparison.Ordinal))
            {
                continue;
            }

            var candidate = string.Join(' ', path.Append(word));
            if (!Commands.ContainsKey(candidate) && !SettingsByCommand.ContainsKey(candidate))
            {
                break;
            }

            path.Add(word);
        }

        return string.Join(' ', path);
    }

    private static CrystalHome ResolveHome(IReadOnlyList<string> words) =>
        new(FindOptionValue(words, "--home") ?? CrystalHome.Resolve().Root);

    private static string ResolveWorkspace(IReadOnlyList<string> words)
    {
        var path = FindOptionValue(words, "--workspace") ?? Environment.CurrentDirectory;
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Environment.CurrentDirectory;
        }
    }

    private static IReadOnlyList<string> Filter(IEnumerable<string> values, string prefix) =>
        values.Where(value => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal).ToArray();

    private static IEnumerable<string> SafeDirectories(string path)
    {
        try
        {
            return Directory.Exists(path) ? Directory.EnumerateDirectories(path).ToArray() : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeFiles(string path, string pattern)
    {
        try
        {
            return Directory.Exists(path) ? Directory.EnumerateFiles(path, pattern).ToArray() : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    private static List<string> Tokenize(string input)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        var quote = '\0';
        var escaped = false;
        var tokenStarted = false;
        foreach (var character in input)
        {
            if (escaped)
            {
                current.Append(character);
                escaped = false;
                tokenStarted = true;
            }
            else if (character == '\\' && quote != '\'')
            {
                escaped = true;
                tokenStarted = true;
            }
            else if (quote != '\0' && character == quote)
            {
                quote = '\0';
                tokenStarted = true;
            }
            else if (quote == '\0' && character is '\'' or '"')
            {
                quote = character;
                tokenStarted = true;
            }
            else if (char.IsWhiteSpace(character) && quote == '\0')
            {
                if (tokenStarted)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    tokenStarted = false;
                }
            }
            else
            {
                current.Append(character);
                tokenStarted = true;
            }
        }

        if (tokenStarted)
        {
            tokens.Add(current.ToString());
        }
        else if (input.Length > 0 && char.IsWhiteSpace(input[^1]))
        {
            tokens.Add(string.Empty);
        }

        return tokens;
    }
}
