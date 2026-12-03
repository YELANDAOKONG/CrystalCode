using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

using Spectre.Console.Cli;

using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Mcp;
using CrystalCode.Engine.Modes;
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
            ["sessions"] = typeof(SessionConvertSettings),
            ["sessions convert"] = typeof(SessionConvertSettings),
            ["plugins"] = typeof(ExtensionSettings),
            ["plugins list"] = typeof(ExtensionSettings),
            ["tools"] = typeof(ExtensionSettings),
            ["mcp"] = typeof(ExtensionSettings),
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
        var line = Environment.GetEnvironmentVariable("COMP_LINE");
        var pointText = Environment.GetEnvironmentVariable("COMP_POINT");
        if (string.IsNullOrEmpty(line) || !int.TryParse(pointText, out var point))
        {
            return 0;
        }

        var version = args.Length == 5 ? args[1] : null;
        var fragment = args.Length >= 4 ? args[^2] : null;
        var locale = Environment.GetEnvironmentVariable("LC_ALL");
        if (string.IsNullOrEmpty(locale))
        {
            locale = Environment.GetEnvironmentVariable("LC_CTYPE");
        }

        if (string.IsNullOrEmpty(locale))
        {
            locale = Environment.GetEnvironmentVariable("LANG");
        }

        if (string.IsNullOrEmpty(locale) || locale is "C" or "POSIX")
        {
            version = null;
        }

        foreach (var candidate in CompleteBashLine(line, point, version, fragment))
        {
            Console.Out.WriteLine(candidate);
        }

        return 0;
    }

    internal static IReadOnlyList<string> CompleteBashLine(string line, int point, string? version, string? fragment)
    {
        var cursor = BashCursor(line, point, version);
        var words = Tokenize(line[..cursor]);
        if (words.Count < 2)
        {
            return [];
        }

        // Readline replaces only the fragment Bash passes as the second completion argument.
        var current = words[^1];
        fragment ??= current;
        if (!current.EndsWith(fragment, StringComparison.Ordinal))
        {
            fragment = Tokenize(fragment).LastOrDefault() ?? string.Empty;
        }

        var kept = current.EndsWith(fragment, StringComparison.Ordinal) ? current[..^fragment.Length] : string.Empty;
        return Complete(words.Skip(1).SkipLast(1).ToArray(), current)
            .Where(candidate => candidate.StartsWith(kept, StringComparison.Ordinal) && !candidate.Any(char.IsControl))
            .Select(candidate => candidate[kept.Length..]).ToArray();
    }

    private static int BashCursor(string line, int point, string? version)
    {
        // Bash through 4.2 reports bytes. Later versions count characters in a multibyte locale.
        if (Version.TryParse(version?.Split('(', 2)[0], out var bash) && (bash.Major > 4 || bash.Major == 4 && bash.Minor >= 3))
        {
            var cursor = 0;
            foreach (var rune in line.EnumerateRunes())
            {
                if (point-- <= 0)
                {
                    break;
                }

                cursor += rune.Utf16SequenceLength;
            }

            return cursor;
        }

        var bytes = Encoding.UTF8.GetBytes(line);
        return Encoding.UTF8.GetCharCount(bytes.AsSpan(0, Math.Clamp(point, 0, bytes.Length)));
    }

    internal static IReadOnlyList<string> CompleteLine(string line, int point)
    {
        var words = Tokenize(line[..Math.Clamp(point, 0, line.Length)]);
        return words.Count < 2 ? [] : Complete(words.Skip(1).SkipLast(1).ToArray(), words[^1]);
    }

    private static IReadOnlyList<string> Complete(IReadOnlyList<string> preceding, string current)
    {
        var commandPath = string.Empty;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var positionals = 0;
        var endOfOptions = false;
        for (var index = 0; index < preceding.Count; index++)
        {
            var word = preceding[index];
            if (!endOfOptions && word == "--")
            {
                endOfOptions = true;
            }
            else if (!endOfOptions && word.StartsWith('-'))
            {
                var parts = word.Split('=', 2);
                var option = FindOption(commandPath, parts[0]);
                if (option is { ValueName: not null })
                {
                    var name = option.LongNames.First();
                    if (parts.Length == 2)
                    {
                        values[name] = parts[1];
                    }
                    else if (index + 1 == preceding.Count)
                    {
                        if (!option.ValueIsOptional || !current.StartsWith('-'))
                        {
                            return ValueCandidates(commandPath, option, values, current);
                        }

                        values[name] = string.Empty;
                    }
                    else if (!option.ValueIsOptional || !preceding[index + 1].StartsWith('-'))
                    {
                        values[name] = preceding[++index];
                    }
                    else
                    {
                        values[name] = string.Empty;
                    }
                }
                else if (option is not null)
                {
                    values[option.LongNames.First()] = string.Empty;
                }
            }
            else if (!endOfOptions && positionals == 0
                && Commands.TryGetValue(commandPath, out var subcommands)
                && subcommands.Contains(word, StringComparer.Ordinal))
            {
                commandPath = commandPath.Length == 0 ? word : $"{commandPath} {word}";
            }
            else
            {
                positionals++;
            }
        }

        if (!endOfOptions && current.StartsWith('-'))
        {
            var parts = current.Split('=', 2);
            if (parts.Length == 2)
            {
                var option = FindOption(commandPath, parts[0]);
                return option is { ValueName: not null }
                    ? ValueCandidates(commandPath, option, values, parts[1])
                        .Select(value => $"{parts[0]}={value}").ToArray()
                    : [];
            }

            var options = OptionAttributes(commandPath).SelectMany(OptionSpellings).Append("--help").Append("-h");
            return Filter(commandPath.Length == 0 ? options.Append("--version") : options, current, StringComparison.Ordinal);
        }

        if (positionals > 0)
        {
            return [];
        }

        if (!endOfOptions && Commands.TryGetValue(commandPath, out var commands))
        {
            return Filter(commands, current, StringComparison.Ordinal);
        }

        return TryReadCandidates(() =>
        {
            var home = CrystalHome.Resolve(values.GetValueOrDefault("home"));
            var workspace = ResolveWorkspace(commandPath, values, home);
            return Filter(ArgumentCandidates(commandPath, home, workspace, values.GetValueOrDefault("source")), current);
        });
    }

    private static IReadOnlyList<string> ValueCandidates(
        string commandPath,
        CommandOptionAttribute option,
        Dictionary<string, string> values,
        string current)
    {
        var name = option.LongNames.First();
        var valueName = option.ValueName!;
        if (valueName.Contains('|'))
        {
            return Filter(valueName.Split('|', StringSplitOptions.TrimEntries), current);
        }

        if (name is "approval" or "format")
        {
            return Filter(name == "approval" ? ["plan", "default", "edit", "review", "audit", "full"] : ["text"], current);
        }

        if (name != "api-base" && (valueName is "PATH" or "FILE"))
        {
            var directoriesOnly = name is "home" or "workspace" or "allow-read" or "allow-write";
            return Filter(PathCandidates(current, directoriesOnly), current, StringComparison.Ordinal);
        }

        return TryReadCandidates(() =>
        {
            var home = CrystalHome.Resolve(values.GetValueOrDefault("home"));
            var workspace = ResolveWorkspace(commandPath, values, home);
            return Filter(name switch
            {
                "mode" => ModeSelection.Names(home, workspace),
                "prompt-set" => PromptSetInventory.List(home)
                    .Where(static entry => entry.Error.Length == 0).Select(static entry => entry.DirectoryName),
                "prompt-attachment" => PromptAttachmentInventory.List(home, workspace)
                    .Where(static entry => entry.Error.Length == 0).Select(static entry => entry.DirectoryName),
                "theme" => ThemeCatalog.Names(home),
                "resume" => ResumeCandidates(commandPath, home, values, current),
                _ when valueName is "PROVIDER" or "MODEL" || ModelSlot(name) is not null =>
                    ModelCandidates(name, valueName, values, LoadSettings(home)),
                _ => []
            }, current);
        });
    }

    private static IEnumerable<string> ArgumentCandidates(string commandPath, CrystalHome home, string workspace, string? source)
    {
        return commandPath switch
        {
            "login" or "logout" => ProviderNames(home),
            "plugins show" or "plugins enable" or "plugins disable" => PluginInventory.List(home, workspace)
                .Where(item => item.Error.Length == 0 && MatchesSource(source, item.Source.ToString()))
                .Select(static item => item.DirectoryName),
            "tools show" or "tools enable" or "tools disable" => ToolSetInventory.List(home, workspace)
                .Where(item => item.Error.Length == 0 && MatchesSource(source, item.Source.Value))
                .Select(static item => item.DirectoryName),
            "mcp show" or "mcp enable" or "mcp disable" => McpInventory.List(home, workspace)
                .Where(item => item.Error.Length == 0 && MatchesSource(source, item.Source.ToString()))
                .Select(static item => item.Name),
            "skills show" => SkillNames(home, workspace),
            "promptsets show" or "promptsets enable" or "promptsets disable" => PromptSetInventory.List(home).Where(static entry => entry.Error.Length == 0).Select(static entry => entry.DirectoryName).ToArray(),
            "prompt-attachments show" or "prompt-attachments enable" or "prompt-attachments disable" => PromptAttachmentInventory.List(home, workspace)
                .Where(entry => entry.Error.Length == 0 && MatchesSource(source, entry.Source))
                .Select(static entry => entry.DirectoryName),
            _ => []
        };
    }

    private static bool MatchesSource(string? source, string candidate) =>
        source is null || source.Equals(candidate, StringComparison.OrdinalIgnoreCase);

    private static CommandOptionAttribute? FindOption(string commandPath, string spelling) =>
        OptionAttributes(commandPath).FirstOrDefault(option => OptionSpellings(option).Contains(spelling, StringComparer.Ordinal));

    private static IEnumerable<CommandOptionAttribute> OptionAttributes(string commandPath) =>
        SettingsByCommand.TryGetValue(commandPath, out var type)
            ? type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .SelectMany(static property => property.GetCustomAttributes<CommandOptionAttribute>())
                .Where(static option => !option.IsHidden)
            : [];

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

    private static string? ModelSlot(string name)
    {
        var suffix = name[(name.LastIndexOf('-') + 1)..];
        return suffix is "thinking" or "context" or "tier" or "speed" ? suffix : null;
    }

    private static IEnumerable<string> ModelCandidates(
        string name, string valueName, Dictionary<string, string> values, HarnessSettings settings)
    {
        var catalog = settings.Catalog;
        if (valueName == "PROVIDER")
        {
            return catalog.Providers.Keys;
        }

        var suffix = ModelSlot(name) ?? (name == "model" ? "model" : "model-id");
        var stem = name[..^suffix.Length].TrimEnd('-');
        var (savedProvider, savedModel) = stem switch
        {
            "approval" => (settings.ApprovalModel.Provider, settings.ApprovalModel.Model),
            "extended-approval" => (settings.ExtendedApproval.Reviewer.Provider, settings.ExtendedApproval.Reviewer.Model),
            "compaction" => (settings.CompactionModel.Provider, settings.CompactionModel.Model),
            "topic" => (settings.TopicModel.Provider, settings.TopicModel.Model),
            "pursue" => (settings.PursueModel.Provider, settings.PursueModel.Model),
            "pursue-compaction" => (settings.PursueModel.Compaction.Provider, settings.PursueModel.Compaction.Model),
            "image" => (settings.ResourceModels.Image.Provider, settings.ResourceModels.Image.Model),
            "audio" => (settings.ResourceModels.Audio.Provider, settings.ResourceModels.Audio.Model),
            "video" => (settings.ResourceModels.Video.Provider, settings.ResourceModels.Video.Model),
            "document" => (settings.ResourceModels.Document.Provider, settings.ResourceModels.Document.Model),
            _ => (settings.Provider.Value, settings.Model)
        };
        var providerOption = stem.Length == 0 ? "provider" : $"{stem}-provider";
        var modelOption = stem.Length == 0 ? "model" : $"{stem}-model-id";
        var provider = new ProviderName(values.GetValueOrDefault(providerOption) ?? savedProvider
            ?? values.GetValueOrDefault("provider") ?? settings.Provider.Value);
        var names = catalog.GetModelNames(provider);
        if (valueName == "MODEL")
        {
            return names;
        }

        var modelName = values.GetValueOrDefault(modelOption)
            ?? (savedModel is null && stem == "pursue" ? values.GetValueOrDefault("model") ?? settings.Model : null)
            ?? (names.Contains(savedModel, StringComparer.Ordinal) ? savedModel : names.FirstOrDefault());
        if (modelName is null)
        {
            return [];
        }

        var model = catalog.GetModel(provider, modelName);
        return suffix switch
        {
            "thinking" => model.Thinking ? ["default", "off", .. model.ThinkingEfforts] : ["default", "off"],
            "context" => model.ContextWindows.SelectMany(static window =>
                new[] { ContextLabel(window), window.ToString(CultureInfo.InvariantCulture) }),
            "tier" => model.ServiceTiers,
            "speed" => model.Speeds,
            _ => []
        };
    }

    private static string ContextLabel(int window)
    {
        const int tokensPerMillion = 1_000_000;
        const int tokensPerThousand = 1_000;
        return window switch
        {
            _ when window % tokensPerMillion == 0 => $"{(window / tokensPerMillion).ToString(CultureInfo.InvariantCulture)}m",
            _ when window % tokensPerThousand == 0 => $"{(window / tokensPerThousand).ToString(CultureInfo.InvariantCulture)}k",
            _ => window.ToString(CultureInfo.InvariantCulture)
        };
    }

    private static HarnessSettings LoadSettings(CrystalHome home)
    {
        try
        {
            return new DiskSettingsStore(home).LoadExistingOrDefaults();
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return HarnessSettings.CreateDefault();
        }
    }

    private static IReadOnlyList<string> ProviderNames(CrystalHome home) =>
        AccountSignIn.List(LoadSettings(home).Catalog).Select(static provider => provider.Name.Value).ToArray();

    private static IEnumerable<string> ResumeCandidates(
        string commandPath, CrystalHome home, Dictionary<string, string> values, string current)
    {
        var configured = LoadSettings(home).SessionStorage;
        var kind = values.GetValueOrDefault("session-storage")?.ToLowerInvariant() switch
        {
            "json" => SessionStorageKind.Json,
            "sqlite" => SessionStorageKind.Sqlite,
            _ => configured.Storage
        };
        var searchAll = values.GetValueOrDefault("search-all-session-storages")?.ToLowerInvariant() switch
        {
            "on" => true,
            "off" => false,
            _ => configured.SearchAllBackends
        };
        if (searchAll || kind == SessionStorageKind.Json)
        {
            foreach (var id in ReadSessionIds(home, SessionStorageKind.Json))
            {
                yield return id;
            }
        }

        if (searchAll || kind == SessionStorageKind.Sqlite)
        {
            foreach (var id in ReadSessionIds(home, SessionStorageKind.Sqlite))
            {
                yield return id;
            }
        }

        if (commandPath != "space")
        {
            yield return "all";
            foreach (var path in PathCandidates(current, directoriesOnly: true))
            {
                yield return path;
            }
        }
    }

    private static IReadOnlyList<string> ReadSessionIds(CrystalHome home, SessionStorageKind kind) =>
        TryReadCandidates(() => new SessionStore(home, new SessionStorageOptions(kind)).ListIds(readOnly: true));

    private static string[] SkillNames(CrystalHome home, string workspace) =>
        SkillDiscovery.Create(home).Collect(workspace).Items.Select(static item => item.Name).ToArray();

    private static IReadOnlyList<string> PathCandidates(string input, bool directoriesOnly) =>
        TryReadCandidates(() =>
        {
            var separator = input.LastIndexOf('/');
            var displayDirectory = separator >= 0 ? input[..(separator + 1)] : string.Empty;
            var namePrefix = input[displayDirectory.Length..];
            var directory = displayDirectory.StartsWith("~/", StringComparison.Ordinal)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), displayDirectory[2..])
                : displayDirectory;
            var root = directory.Length == 0 ? Environment.CurrentDirectory : directory;
            return Directory.EnumerateFileSystemEntries(root)
                .Where(path => !directoriesOnly || Directory.Exists(path))
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => name.StartsWith(namePrefix, StringComparison.Ordinal)
                    && (!name.StartsWith('.') || namePrefix.StartsWith('.')))
                .Select(name => $"{displayDirectory}{name}").ToArray();
        });

    private static string ResolveWorkspace(string commandPath, Dictionary<string, string> values, CrystalHome home) =>
        commandPath == "space" || values.ContainsKey("space")
            ? home.SpaceDirectory
            : Path.GetFullPath(values.GetValueOrDefault("workspace") ?? Environment.CurrentDirectory);

    private static IReadOnlyList<string> Filter(
        IEnumerable<string> values, string prefix, StringComparison comparison = StringComparison.OrdinalIgnoreCase) =>
        values.Where(value => value.StartsWith(prefix, comparison))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static IReadOnlyList<string> TryReadCandidates(Func<IReadOnlyList<string>> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return [];
        }
    }

    private static bool IsUnavailable(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or ArgumentException or KeyNotFoundException or NotSupportedException
            or DbException;

    private static List<string> Tokenize(string input)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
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
