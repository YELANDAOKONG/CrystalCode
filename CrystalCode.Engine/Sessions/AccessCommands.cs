using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// <c>/access</c>: the session's directory rules and this workspace's defaults.
/// Directory access applies to the built-in file tools, not to shell or
/// extension process isolation.
/// </summary>
internal sealed class AccessCommands(IAccessHost host)
{
    private const string AccessUsage =
        "Use /access, /access add <path> read|write, /access remove <path>, /access default, /access default add <path> read|write, or /access default remove <path>.";

    public void Change(string argument)
    {
        var text = argument.Trim();
        if (text.Length == 0)
        {
            host.Note("Workspace  " + host.Workspace.Access.ModeFor(host.Workspace.Root, host.Workspace.Root) + "  " + host.Workspace.Root);
            foreach (var rule in host.Workspace.Access.Snapshot())
            {
                host.Note("Access  " + rule.Mode + "  " + rule.Path);
            }

            host.Note("Directory access applies to built-in file tools, not shell or extension process isolation.");
            return;
        }

        if (text.Equals("default", StringComparison.Ordinal)
            || text.StartsWith("default ", StringComparison.Ordinal))
        {
            var rest = text.Length == "default".Length
                ? string.Empty
                : text["default".Length..].Trim();
            ChangeDefault(rest);
            return;
        }

        if (host.TurnOrCompactionRunning)
        {
            host.Error("Finish the current turn before changing directory access.");
            return;
        }

        if (text.StartsWith("add ", StringComparison.Ordinal))
        {
            if (!TrySplitAccessAdd(text, out var path, out var mode))
            {
                host.Error(AccessUsage);
                return;
            }

            if (!host.TrySetDirectoryAccess(path, mode, out var error))
            {
                host.Error(error);
                return;
            }

            host.Note("Access updated  " + mode + "  " + path);
            return;
        }

        if (text.StartsWith("remove ", StringComparison.Ordinal))
        {
            var path = UnquoteAccessPath(text[7..]);
            if (!host.Workspace.TryGetEntryPath(path, out var entryPath, out var error))
            {
                host.Error(error);
                return;
            }

            var removed = host.Workspace.Access.RemoveByEntryPath(Path.TrimEndingDirectorySeparator(entryPath));
            if (!removed)
            {
                if (!host.Workspace.TryGetFullPath(path, out var fullPath, out error))
                {
                    host.Error(error);
                    return;
                }

                removed = host.Workspace.Access.Remove(Path.TrimEndingDirectorySeparator(fullPath));
            }

            if (!removed)
            {
                host.Error("No session access rule for that directory.");
                return;
            }

            host.AccessRemoved();
            host.Note("Access removed  " + entryPath);
            return;
        }

        host.Error(AccessUsage);
    }

    private void ChangeDefault(string text)
    {
        var store = new WorkspaceAccessStore(host.Home);
        if (text.Length == 0)
        {
            if (!store.TryList(host.Workspace.Root, out var rules, out var listError))
            {
                host.Error(listError);
                return;
            }

            if (rules.Count == 0)
            {
                host.Note("No default directories for this workspace.");
                return;
            }

            foreach (var rule in rules)
            {
                host.Note("Default  " + rule.Mode + "  " + rule.Path);
            }

            return;
        }

        if (host.TurnOrCompactionRunning)
        {
            host.Error("Finish the current turn before changing directory access.");
            return;
        }

        if (text.StartsWith("add ", StringComparison.Ordinal))
        {
            if (!TrySplitAccessAdd(text, out var path, out var mode))
            {
                host.Error(AccessUsage);
                return;
            }

            if (!host.TryResolveDirectoryAccess(path, mode, out var rule, out var resolveError))
            {
                host.Error(resolveError);
                return;
            }

            if (!store.TrySet(host.Workspace.Root, rule, out var saveError))
            {
                host.Error(saveError);
                return;
            }

            if (!host.TrySetDirectoryAccess(path, mode, out var sessionError))
            {
                host.Error(sessionError);
                return;
            }

            host.Note("Default access updated  " + mode + "  " + path);
            return;
        }

        if (text.StartsWith("remove ", StringComparison.Ordinal))
        {
            var path = UnquoteAccessPath(text[7..]);
            if (!host.Workspace.TryGetEntryPath(path, out var entryPath, out var pathError))
            {
                host.Error(pathError);
                return;
            }

            entryPath = Path.TrimEndingDirectorySeparator(entryPath);
            string? canonical = null;
            if (host.Workspace.TryGetFullPath(path, out var fullPath, out _))
            {
                canonical = Path.TrimEndingDirectorySeparator(fullPath);
            }

            if (!store.TryRemove(host.Workspace.Root, entryPath, canonical, out var removed, out var removeError))
            {
                host.Error(removeError);
                return;
            }

            if (!removed)
            {
                host.Error("No default access rule for that directory.");
                return;
            }

            var sessionRemoved = host.Workspace.Access.RemoveByEntryPath(entryPath);
            if (!sessionRemoved && canonical is not null)
            {
                sessionRemoved = host.Workspace.Access.Remove(canonical);
            }

            if (sessionRemoved)
            {
                host.AccessRemoved();
            }

            host.Note("Default access removed  " + entryPath);
            return;
        }

        host.Error(AccessUsage);
    }

    private static bool TrySplitAccessAdd(string text, out string path, out string mode)
    {
        path = string.Empty;
        mode = string.Empty;
        var split = text.LastIndexOf(' ');
        if (split <= "add ".Length)
        {
            return false;
        }

        path = UnquoteAccessPath(text[4..split]);
        mode = text[(split + 1)..];
        return true;
    }

    private static string UnquoteAccessPath(string path)
    {
        var trimmed = path.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"'
            ? trimmed[1..^1]
            : trimmed;
    }
}
