using System.Text;

using Crystal.Chat;
using Crystal.Tools;
using CrystalCode.Engine.Estimation;

namespace CrystalCode.Engine.Compaction;

/// <summary>
/// Conservative local estimate: four ASCII characters per token and one token
/// per non-ASCII Unicode scalar. Provider-reported usage remains authoritative.
/// </summary>
public static class TokenEstimator
{
    public const double CharactersPerToken = 4;

    public static int Characters(int count)
    {
        if (count <= 0)
        {
            return 0;
        }

        return Math.Max(0, (int)Math.Ceiling(count / CharactersPerToken));
    }

    public static int Text(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return 0;
        }

        if (EstimationScope.Current?.Estimate(value) is int estimated)
        {
            return estimated;
        }

        return Classic(value);
    }

    internal static int Classic(string value)
    {
        var asciiCharacters = 0;
        var nonAsciiScalars = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.IsAscii)
            {
                asciiCharacters++;
            }
            else
            {
                nonAsciiScalars++;
            }
        }

        return Characters(asciiCharacters) + nonAsciiScalars;
    }

    public static int Items(IReadOnlyList<ChatItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return Range(items, 0, items.Count);
    }

    public static int Range(IReadOnlyList<ChatItem> items, int start, int count)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (start < 0 || count < 0 || start + count > items.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(start));
        }

        var total = 0;
        var end = start + count;
        for (var i = start; i < end; i++)
        {
            total = (int)Math.Min(int.MaxValue, (long)total + Item(items[i]));
        }

        return total;
    }

    private static int Reasoning(ChatReasoningItem item)
    {
        var text = 0;
        foreach (var segment in item.Content.TextSegments)
        {
            text = (int)Math.Min(int.MaxValue, (long)text + Text(segment.Text));
        }

        // Responses replay JSON contains readable text already counted above and
        // can carry a large encrypted envelope. Its wire size is not a token count.
        if (item.Content.State is not { } opaque || opaque.Format == "openai.responses.reasoning")
        {
            return text;
        }

        // Other state can carry model-visible content beyond the readable text,
        // but adding both sizes would count the shared text twice.
        return Math.Max(text, Characters(opaque.Data.Length));
    }

    /// <summary>
    /// Context size when the provider's last report is still in the list: that
    /// report plus an estimate of the items after it. Returns false when there
    /// is no anchor or the anchored item is gone, for example after compaction.
    /// </summary>
    public static bool TryContext(IReadOnlyList<ChatItem> items, ContextAnchor? anchor, out int tokens)
    {
        ArgumentNullException.ThrowIfNull(items);
        tokens = 0;
        if (anchor is null)
        {
            return false;
        }

        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(items[i], anchor.Last))
            {
                continue;
            }

            var total = anchor.Tokens + Range(items, i + 1, items.Count - i - 1);
            tokens = (int)Math.Min(int.MaxValue, total);
            return true;
        }

        return false;
    }

    public static int Context(IReadOnlyList<ChatItem> items, ContextAnchor? anchor) =>
        TryContext(items, anchor, out var tokens) ? tokens : Items(items);

    public static int Item(ChatItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item switch
        {
            ChatMessage message => Text(message.Text),
            ToolCall call => (int)Math.Min(int.MaxValue, (long)Text(call.Name) + Text(call.Arguments)),
            ToolResult result => Text(result.Text),
            ChatReasoningItem reasoning => Reasoning(reasoning),
            _ => 0
        };
    }
}
