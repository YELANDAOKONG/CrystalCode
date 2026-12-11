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

    public static IEnumerable<Match> ImageMatches(string text) =>
        TrustedMarker().Matches(text).Where(IsImage);

    public static IEnumerable<(Match Match, ResourceKind Kind, int Number)> Matches(string text)
    {
        foreach (Match match in TrustedMarker().Matches(text))
        {
            if (int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                && number > 0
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
        TrustedMarker().Replace(text, static match => match.Value[1..]);

    private static bool IsImage(Match match) => match.Groups["kind"].Value == ResourceKinds.Title(ResourceKind.Image);

    public static IReadOnlyList<ChatItem> ForTextModel(IReadOnlyList<ChatItem> items) =>
    [
        .. items.Select(item => item switch
        {
            ChatMessage message => new ChatMessage(message.Role, Display(message.Text)),
            ToolResult result => new ToolResult(
                result.CallId,
                Display(result.Text),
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

    private static string TagLegacyText(string text, IReadOnlySet<int> imageNumbers) =>
        ImageMarker().Replace(text, match =>
        {
            if (match.Index > 0
                && text[match.Index - 1] == Prefix)
            {
                return match.Value;
            }

            return int.TryParse(match.Groups[1].Value, out var number)
                && imageNumbers.Contains(number)
                ? Prefix + match.Value
                : match.Value;
        });

    [GeneratedRegex(@"\u2063\[(?<kind>Image|Audio|Video|Document) #(\d+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex TrustedMarker();

    [GeneratedRegex(@"\[Image #(\d+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex ImageMarker();
}
