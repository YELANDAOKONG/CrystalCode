using System.Text.Json;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Server.Endpoints;

namespace CrystalCode.Server.Wire;

/// <summary>Reads ordered text and attachment references from a Server request.</summary>
internal static class ContentInput
{
    public static SessionContent? Read(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = new List<SessionContentPart>();
        foreach (var part in value.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            switch (Json.String(part, "type"))
            {
                case "text" when Json.String(part, "text") is { } text:
                    parts.Add(new SessionTextPart(text));
                    break;
                case "attachment" when ResourceKinds.TryParse(Json.String(part, "kind"), out var kind)
                    && part.TryGetProperty("number", out var number)
                    && number.ValueKind == JsonValueKind.Number
                    && number.TryGetInt32(out var id) && id > 0:
                    parts.Add(new SessionAttachmentPart(kind, id));
                    break;
                default:
                    return null;
            }
        }

        return new SessionContent(parts);
    }
}
