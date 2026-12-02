using System.Text;

using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Reasoning;

namespace CrystalCode.Engine.Tools.Resources;

/// <summary>
/// Asks a separate description model to describe one media block. The side
/// request carries no tools and is not part of the session transcript.
/// </summary>
public sealed class ResourceDescriber
{
    private readonly Func<IStreamingMultimodalChatClient> _client;
    private readonly string _systemText;
    private readonly Func<string?, string> _userText;
    private readonly ReasoningOptions? _reasoning;

    /// <param name="userText">Builds the user message text from the optional question.</param>
    public ResourceDescriber(
        Func<IStreamingMultimodalChatClient> client,
        string systemText,
        ReasoningOptions? reasoning,
        Func<string?, string> userText)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(systemText);
        ArgumentNullException.ThrowIfNull(userText);
        _client = client;
        _systemText = systemText.Trim();
        _reasoning = reasoning;
        _userText = userText;
    }

    public async Task<string> DescribeAsync(
        MultimodalContent resource,
        string? question,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resource);
        cancellationToken.ThrowIfCancellationRequested();
        var client = _client();
        var response = await client.CompleteAsync(
            new MultimodalChatRequest(
                [
                    new MultimodalMessage(
                        MultimodalChatRole.System,
                        [new TextContent(_systemText)]),
                    new MultimodalMessage(
                        MultimodalChatRole.User,
                        [new TextContent(_userText(question)), resource])
                ],
                reasoning: _reasoning),
            cancellationToken);
        return ReadDescription(response);
    }

    private static string ReadDescription(MultimodalChatResponse response)
    {
        var builder = new StringBuilder();
        foreach (var item in response.Candidates[0].Items)
        {
            if (item is not MultimodalMessage message
                || message.Role != MultimodalChatRole.Assistant)
            {
                continue;
            }

            foreach (var content in message.Contents)
            {
                if (content is not TextContent { Text.Length: > 0 } text)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append('\n');
                }

                builder.Append(text.Text);
            }
        }

        return builder.ToString();
    }
}
