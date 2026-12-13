using CrystalCode.Display.Composer;
using CrystalCode.Engine.Sessions;

namespace CrystalCode.Terminal;

/// <summary>
/// Projects engine slash completions onto the composer's picker options.
/// </summary>
internal static class SlashOptionMap
{
    private static readonly SlashOption CopyOption = new("copy", "Copy the latest reply as Markdown, choose a message or range",
        ["copy"], [new SlashOption("select", "Choose a user or assistant message", ["select"]),
            new SlashOption("range", "Select part of a message with the keyboard", ["range"])], ArgumentsOptional: true);

    public static IReadOnlyList<SlashOption> From(IReadOnlyList<SlashCompletion> completions)
    {
        ArgumentNullException.ThrowIfNull(completions);
        var options = new List<SlashOption>(completions.Count);
        foreach (var completion in completions)
        {
            if (!completion.Name.Equals(CopyOption.Name, StringComparison.OrdinalIgnoreCase))
            {
                options.Add(From(completion));
            }
        }

        options.Add(CopyOption);
        return options.Select(option => option.Name == "pursue"
            ? option with { Arguments = [new SlashOption("view", "Inspect pursue checks and evidence (F9)", ["view"]), .. option.ArgumentOptions] }
            : option).ToArray();
    }

    public static SlashOption From(SlashCompletion completion)
    {
        ArgumentNullException.ThrowIfNull(completion);
        return new SlashOption(
            completion.Name,
            completion.Help,
            completion.Keys,
            completion.Arguments?.Select(From).ToArray(),
            completion.ArgumentsOptional,
            completion.ArgumentsAfterValue?.Select(From).ToArray());
    }
}
