using System.Text.Json;

using Crystal.Multimodal.Chat;
using CrystalCode.Plugins.Clients;

namespace CrystalCode.Providers.Protocol.Interfaces;
internal interface IMultimodalProtocolCodec : IProtocolRequestCodec<MultimodalChatRequest>
{
    string Path { get; }

    string GetPath(bool stream) => Path;

    bool UsesJsonLines => false;

    MultimodalChatCapabilities Capabilities { get; }

    ProviderRequestUsage? ReadRequestUsage(JsonElement root, ProviderRequestUsage previous) => null;

    Func<JsonElement, ProviderRequestUsage, ProviderRequestUsage?> CreateRequestUsageReader() => ReadRequestUsage;

    MultimodalChatResponse ReadResponse(JsonElement root);

    Func<JsonElement, MultimodalChatResponse?>? StreamCompletionReader => null;

    IMultimodalProtocolStreamParser CreateStreamParser();
}
