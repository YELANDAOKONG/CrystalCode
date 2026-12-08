namespace CrystalCode.Engine.Home;

/// <summary>
/// Resolves the <c>~/.crystal</c> data directory and its well-known files.
/// </summary>
public sealed class CrystalHome
{
    public const string EnvironmentVariableName = "CRYSTAL_HOME";
    public const string SpaceDirectoryName = "space";
    private const string DirectoryName = ".crystal";

    public CrystalHome(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }

    public string ConfigPath => Path.Combine(Root, "config.json");

    public string ProvidersPath => Path.Combine(Root, "providers.json");

    public string ProvidersDirectory => Path.Combine(Root, "providers");

    public string PromptHistoryPath => Path.Combine(Root, "prompt-history.jsonl");

    public string ShortcutsDirectory => Path.Combine(Root, "shortcuts");

    public string CredentialsPath => Path.Combine(Root, "credentials.json");

    public string WebCredentialsPath => Path.Combine(Root, "web-credentials.json");

    public string AuthenticationCredentialsPath => Path.Combine(Root, "authentication-credentials.json");

    public string AuthenticationCredentialsLockPath => Path.Combine(Root, "authentication-credentials.lock");

    public string PermissionsPath => Path.Combine(Root, "permissions.json");

    public string TrustedPath => Path.Combine(Root, "trusted.json");

    public string AccessPath => Path.Combine(Root, "access.json");

    public string SessionsDirectory => Path.Combine(Root, "sessions");

    public string MediaDirectory => Path.Combine(Root, "media");

    public string LogsDirectory => Path.Combine(Root, "logs");

    public string PluginsDirectory => Path.Combine(Root, "plugins");

    public string ToolsDirectory => Path.Combine(Root, "tools");

    public string McpDirectory => Path.Combine(Root, "mcp");

    public string McpConfigPath => Path.Combine(Root, "mcp.json");

    public string ThemesDirectory => Path.Combine(Root, "themes");

    public string PromptsDirectory => Path.Combine(Root, "prompts");

    public string PromptSetsDirectory => Path.Combine(Root, "promptsets");

    public string PromptAttachmentsDirectory => Path.Combine(Root, "prompt-attachments");

    public string InstructionsPath => Path.Combine(Root, "instructions.md");

    public string SpaceDirectory => Path.Combine(Root, SpaceDirectoryName);

    /// <summary>The files <c>crystal web</c> serves. Nothing is built in.</summary>
    public string WebDirectory => Path.Combine(Root, "web");

    public string DataDirectory => Path.Combine(Root, "data");

    public static CrystalHome Resolve(string? root = null)
    {
        if (!string.IsNullOrWhiteSpace(root))
        {
            return new CrystalHome(root);
        }

        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return new CrystalHome(fromEnvironment);
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile))
        {
            throw new InvalidOperationException(
                "The user profile directory is not available.");
        }

        return new CrystalHome(Path.Combine(userProfile, DirectoryName));
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(SessionsDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(PluginsDirectory);
        Directory.CreateDirectory(ToolsDirectory);
    }
}
