using System.Text.Json;

using Crystal.Chat;
using CrystalCode.Plugins.Clients;

namespace CrystalCode.Providers.Protocol.Interfaces;
internal interface IProtocolCodec : IProtocolRequestCodec<ChatRequest>
{
    string Path { get; }

    string GetPath(bool stream) => Path;

    bool UsesJsonLines => false;

    ProviderRequestUsage? ReadRequestUsage(JsonElement root, ProviderRequestUsage previous) => null;

    Func<JsonElement, ProviderRequestUsage, ProviderRequestUsage?> CreateRequestUsageReader() => ReadRequestUsage;

    ChatResponse ReadResponse(JsonElement root);

    Func<JsonElement, ChatResponse?>? StreamCompletionReader => null;

    IProtocolStreamParser CreateStreamParser();
}
