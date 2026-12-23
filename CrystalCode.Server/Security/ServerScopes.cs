using CrystalCode.Engine.Sessions;

namespace CrystalCode.Server.Security;

/// <summary>
/// Parses scope names and assigns the scope a slash command needs. Every
/// <see cref="SessionVerb"/> has an entry, so a new verb fails the build's
/// parity test until it is classified.
/// </summary>
public static class ServerScopes
{
    public static string Name(ServerScope scope) => scope switch
    {
        ServerScope.Observe => "observe",
        ServerScope.Operate => "operate",
        ServerScope.Admin => "admin",
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Scope is not supported.")
    };

    public static bool TryParse(string? text, out ServerScope scope)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "observe":
                scope = ServerScope.Observe;
                return true;
            case "operate":
                scope = ServerScope.Operate;
                return true;
            case "admin":
                scope = ServerScope.Admin;
                return true;
            default:
                scope = ServerScope.Observe;
                return false;
        }
    }

    /// <summary>
    /// The scope <paramref name="input"/> needs. Plain text and reports need
    /// <see cref="ServerScope.Operate"/>; commands that change trust, access,
    /// approval, the workspace, or saved configuration need
    /// <see cref="ServerScope.Admin"/>.
    /// </summary>
    public static ServerScope ForInput(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return SessionCommand.TryParse(input.Trim(), out var command)
            ? ForVerb(command.Verb, command.Argument)
            : ServerScope.Operate;
    }

    // Mode is an operator action. New settings require admin by default.
    internal static ServerScope ForOption(string id) =>
        id == "mode" ? ServerScope.Operate : ServerScope.Admin;

    public static ServerScope ForVerb(SessionVerb verb, string argument = "")
    {
        ArgumentNullException.ThrowIfNull(argument);
        return verb switch
        {
            SessionVerb.None => ServerScope.Operate,
            SessionVerb.Help => ServerScope.Operate,
            SessionVerb.Plan => ServerScope.Operate,
            SessionVerb.Mode => ServerScope.Operate,
            SessionVerb.Status => ServerScope.Operate,
            SessionVerb.Stats => ServerScope.Operate,
            SessionVerb.Btw => ServerScope.Operate,
            SessionVerb.Clear => ServerScope.Operate,
            SessionVerb.Fork => ServerScope.Operate,
            SessionVerb.Child => ServerScope.Operate,
            SessionVerb.Retry => ServerScope.Operate,
            SessionVerb.Sessions => ServerScope.Operate,
            SessionVerb.Compact => IsDisplayOnly(argument) ? ServerScope.Operate : ServerScope.Admin,
            // on and off write config.json; the other forms change only this session.
            SessionVerb.Trim => IsSwitch(argument) ? ServerScope.Admin : ServerScope.Operate,
            SessionVerb.Todos => argument.Trim().Length == 0 ? ServerScope.Operate : ServerScope.Admin,
            SessionVerb.Attach => ServerScope.Operate,
            // Running or stopping the objective is an operator action; model and limit forms write config.json.
            SessionVerb.Pursue => IsPursueControl(argument) ? ServerScope.Operate : ServerScope.Admin,
            // A bare command or a kind lists; every other form writes config.json.
            // A bare /topic shows; naming the session and configuring naming write state.
            SessionVerb.Topic => argument.Trim().Length == 0 ? ServerScope.Operate : ServerScope.Admin,
            SessionVerb.Title => ServerScope.Admin,
            SessionVerb.Describe => IsResourceListing(argument) ? ServerScope.Operate : ServerScope.Admin,
            SessionVerb.Quick => ServerScope.Operate,
            SessionVerb.Edit => ServerScope.Operate,
            SessionVerb.Export => ServerScope.Operate,
            SessionVerb.Unknown => ServerScope.Operate,
            SessionVerb.Approval => ServerScope.Admin,
            SessionVerb.Thinking => ServerScope.Admin,
            SessionVerb.Context => ServerScope.Admin,
            SessionVerb.Tier => ServerScope.Admin,
            SessionVerb.Speed => ServerScope.Admin,
            SessionVerb.Estimator => ServerScope.Admin,
            SessionVerb.Tokens => ServerScope.Admin,
            SessionVerb.Model => ServerScope.Admin,
            SessionVerb.PromptSet => ServerScope.Admin,
            SessionVerb.PromptAttachment => ServerScope.Admin,
            SessionVerb.StatusLine => ServerScope.Admin,
            SessionVerb.Cd => argument.Trim().Length == 0 ? ServerScope.Operate : ServerScope.Admin,
            SessionVerb.Space => ServerScope.Admin,
            SessionVerb.Trust => ServerScope.Admin,
            SessionVerb.Rules => ServerScope.Admin,
            SessionVerb.Theme => argument.Trim().Length == 0 ? ServerScope.Operate : ServerScope.Admin,
            // on and off write config.json; test runs the operator's command on the server host.
            SessionVerb.Notify => argument.Trim().Length == 0 ? ServerScope.Operate : ServerScope.Admin,
            // A bare command shows entries; every other form writes config.json.
            SessionVerb.Formatters => argument.Trim().Length == 0 ? ServerScope.Operate : ServerScope.Admin,
            SessionVerb.Access => ServerScope.Admin,
            SessionVerb.Resume => ServerScope.Admin,
            SessionVerb.Agents => ServerScope.Admin,
            SessionVerb.NativeTools => argument.Trim().Length == 0 ? ServerScope.Operate : ServerScope.Admin,
            SessionVerb.Tools => argument.Trim().Length == 0 ? ServerScope.Operate : ServerScope.Admin,
            SessionVerb.Plugins => argument.Trim().Length == 0 ? ServerScope.Operate : ServerScope.Admin,
            SessionVerb.Skills => argument.Trim().Length == 0 ? ServerScope.Operate : ServerScope.Admin,
            // A bare command shows the choices; every other form writes config.json.
            SessionVerb.Web => argument.Trim().Length == 0 ? ServerScope.Operate : ServerScope.Admin,
            SessionVerb.Mcp => IsListing(argument) ? ServerScope.Operate : ServerScope.Admin,
            SessionVerb.Verbose => ServerScope.Admin,
            SessionVerb.Quit => ServerScope.Admin,
            // The engine refuses both without a front-end browser, but a login write is admin.
            SessionVerb.Login => ServerScope.Admin,
            SessionVerb.Logout => ServerScope.Admin,
            // A verb added to the engine must be classified here first.
            _ => throw new ArgumentOutOfRangeException(nameof(verb), verb, "The command has no server scope.")
        };
    }

    private static bool IsPursueControl(string argument)
    {
        var word = argument.Trim().Split(' ', 2)[0];
        return word.Length == 0
            || word.Equals("status", StringComparison.OrdinalIgnoreCase)
            || word.Equals("start", StringComparison.OrdinalIgnoreCase)
            || word.Equals("pause", StringComparison.OrdinalIgnoreCase)
            || word.Equals("resume", StringComparison.OrdinalIgnoreCase)
            || word.Equals("clear", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSwitch(string argument)
    {
        var text = argument.Trim();
        return text.Equals("on", StringComparison.OrdinalIgnoreCase)
            || text.Equals("off", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A bare /compact summarizes; every argument form writes config.json.</summary>
    private static bool IsDisplayOnly(string argument)
    {
        var text = argument.Trim();
        return text.Length == 0 || text.Equals("full", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsResourceListing(string argument)
    {
        var words = argument.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0
            || words.Length == 1
            || words.Length == 2 && words[1].Equals("model", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsListing(string argument)
    {
        var text = argument.Trim();
        return text.Length == 0
            || text.Equals("list", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("show ", StringComparison.OrdinalIgnoreCase);
    }
}
