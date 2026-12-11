using System.Globalization;
using System.Text.RegularExpressions;

using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Attachment marker spelling and provenance. A marker is trusted only when it
/// carries <see cref="Prefix"/>; the same text without the prefix is plain
/// user text. Front ends submit attached markers with the prefix and strip it
/// with <see cref="Display(string)"/> for presentation.
/// </summary>
public static partial class AttachmentMarkerText
{
    /// <summary>
    /// Invisible character placed before an attachment marker.
    /// </summary>
    public const char Prefix = '\u2063';

    public static string Tag(ResourceKind kind, int number) =>
        FormattableString.Invariant($"{Prefix}[{ResourceKinds.Title(kind)} #{number}]");

    public static string TagImage(int number) => Tag(ResourceKind.Image, number);

    public static IEnumerable<(Match Match, ResourceKind Kind, int Number)> Matches(string text)
    {
        foreach (Match match in MarkerPattern().Matches(text))
        {
            if (match.Groups["trusted"].Success
                && TryReadNumber(match, out var number)
                && ResourceKinds.TryParse(match.Groups["kind"].Value, out var kind))
            {
                yield return (match, kind, number);
            }
        }
    }

    internal static IEnumerable<(ResourceKind Kind, int Number)> DraftMatches(string text) =>
        Matches(text).Where(marker => marker.Kind != ResourceKind.Image)
            .Select(marker => (marker.Kind, marker.Number)).Distinct();

    public static string Display(string text) =>
        MarkerPattern().Replace(text, static match => match.Groups["trusted"].Success ? match.Value[1..] : match.Value);

    /// <summary>Keeps the submitted attachment bindings when a user-message hook rewrites the text.</summary>
    internal static string PreserveBindings(string submitted, string rewritten)
    {
        var text = Display(rewritten);
        if (string.Equals(text, Display(submitted), StringComparison.Ordinal))
        {
            return submitted;
        }

        var attachments = Matches(submitted).Select(marker => (marker.Kind, marker.Number)).Distinct();
        foreach (var (kind, number) in attachments)
        {
            var marker = Tag(kind, number);
            var index = text.IndexOf(marker[1..], StringComparison.Ordinal);
            if (index >= 0)
            {
                text = text.Insert(index, Prefix.ToString());
            }
            else
            {
                text = text.Length == 0 ? marker : $"{text}\n\n{marker}";
            }
        }

        return text;
    }

    public static IReadOnlyList<ChatItem> ForTextModel(IReadOnlyList<ChatItem> items) =>
    [
        .. items.Select(item => item switch
        {
            ChatMessage message => new ChatMessage(message.Role,
                SessionContent.TryGet(message, out var content) ? content.ToModelText() : Display(message.Text)),
            ToolResult result => new ToolResult(
                result.CallId,
                SessionContent.FromToolResult(result).ToModelText(),
                result.Status),
            _ => item
        })
    ];

    public static List<ChatItem> TagLegacy(
        IReadOnlyList<ChatItem> items,
        IReadOnlySet<int> imageNumbers)
    {
        return
        [
            .. items.Select(item => item switch
            {
                ChatMessage message when message.Role == ChatRole.User => new ChatMessage(
                    message.Role,
                    TagLegacyText(message.Text, imageNumbers)),
                ToolResult result => new ToolResult(
                    result.CallId,
                    TagLegacyText(result.Text, imageNumbers),
                    result.Status),
                _ => item
            })
        ];
    }

    internal static string TagLegacyText(string text, IReadOnlySet<int> imageNumbers) =>
        MarkerPattern().Replace(text, match =>
            !match.Groups["trusted"].Success
            && match.Groups["kind"].Value == ResourceKinds.Title(ResourceKind.Image)
            && TryReadNumber(match, out var number)
            && imageNumbers.Contains(number)
                ? Prefix + match.Value
                : match.Value);

    private static bool TryReadNumber(Match match, out int number) =>
        int.TryParse(match.Groups["number"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out number)
        && number > 0;

    [GeneratedRegex(@"(?<trusted>\u2063)?\[(?<kind>Image|Audio|Video|Document) #(?<number>[0-9]+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex MarkerPattern();
}
