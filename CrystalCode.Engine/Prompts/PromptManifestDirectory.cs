namespace CrystalCode.Engine.Prompts;

internal static class PromptManifestDirectory
{
    public static bool TryAccept(
        string directory,
        string name,
        string kind,
        IList<string> notes,
        out PromptManifest? manifest,
        bool anyNamedPrompt = false)
    {
        manifest = null;
        if (!(anyNamedPrompt ? HasNamedPrompt(directory) : HasPrompt(directory)))
        {
            notes.Add($"{kind} '{name}' was skipped: no prompt files were found.");
            return false;
        }

        if (!PromptManifestFile.TryRead(directory, out manifest, out var error))
        {
            notes.Add($"{kind} '{name}' was skipped: {error}");
            return false;
        }

        return true;
    }

    public static bool HasPrompt(string directory) =>
        PromptFiles.ReadNamed(directory, PromptNames.Work) is not null
        || PromptFiles.ReadNamed(directory, PromptNames.Plan) is not null
        || PromptFiles.ReadNamed(directory, PromptNames.Review) is not null
        || PromptFiles.ReadNamed(directory, PromptNames.PursueSystem) is not null
        || ResourceDescriptionPrompt.BuiltIns.Any(prompt => prompt.SupportsAttachments
            && (PromptFiles.ReadNamed(directory, prompt.SystemName) is not null
                || PromptFiles.ReadNamed(directory, prompt.UserName) is not null))
        || HasAgentPrompt(directory);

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

    public static bool HasAgentPrompt(string directory)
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
