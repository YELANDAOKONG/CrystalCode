namespace CrystalCode.Commands;

internal static class ShellCompletion
{
    internal static async Task<int> RunAsync(string[] args)
    {
        var candidates = args is ["__complete", "--words"]
            ? await ReadWordCandidatesAsync(Console.In)
            : BashCompletion.ReadCandidates(args);

        foreach (var candidate in candidates)
        {
            await Console.Out.WriteLineAsync(candidate);
        }

        return 0;
    }

    internal static async Task<IReadOnlyList<string>> ReadWordCandidatesAsync(TextReader input)
    {
        // NUL framing preserves empty and quoted words without putting the input on the process command line.
        var request = await input.ReadToEndAsync();
        if (!request.EndsWith('\0'))
        {
            return [];
        }

        var words = request[..^1].Split('\0');
        return CommandCompletion.Complete(words[1..], words[0])
            .Where(static candidate => !candidate.Any(char.IsControl)).ToArray();
    }
}
