using System.Text;

namespace CrystalCode.Commands;

internal static class BashCompletion
{
    internal static IReadOnlyList<string> ReadCandidates(string[] args)
    {
        var line = Environment.GetEnvironmentVariable("COMP_LINE");
        var pointText = Environment.GetEnvironmentVariable("COMP_POINT");
        if (string.IsNullOrEmpty(line) || !int.TryParse(pointText, out var point))
        {
            return [];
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

        return CompleteBashLine(line, point, version, fragment);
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
        return CommandCompletion.Complete(words.Skip(1).SkipLast(1).ToArray(), current)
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
