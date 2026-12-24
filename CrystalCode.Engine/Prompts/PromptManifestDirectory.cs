namespace CrystalCode.Engine.Prompts;

internal static class PromptManifestDirectory
{
    public static bool TryAccept(
        string directory,
        string name,
        string kind,
        IList<string> notes,
        out PromptManifest? manifest)
    {
        if (!TryRead(directory, out manifest, out var error))
        {
            notes.Add($"{kind} '{name}' was skipped: {error}");
            return false;
        }

        return true;
    }

    public static bool TryRead(string directory, out PromptManifest? manifest, out string error)
    {
        if (!HasNamedPrompt(directory))
        {
            manifest = null;
            error = "no prompt files were found.";
            return false;
        }

        return PromptManifestFile.TryRead(directory, out manifest, out error);
    }

    public static bool HasNamedPrompt(string directory)
    {
        foreach (var name in PromptNames.Overlay)
        {
            if (PromptFiles.ReadNamed(directory, name) is not null)
            {
                return true;
            }
        }

        return HasAgentPrompt(directory);
    }

    private static bool HasAgentPrompt(string directory)
    {
        foreach (var name in PromptNames.Agents)
        {
            if (PromptFiles.ReadAgent(directory, name) is not null)
            {
                return true;
            }
        }

        return false;
    }

    public static string Title(string directoryName, PromptManifest manifest) =>
        manifest.Title.Length == 0 ? directoryName : manifest.Title;
}
