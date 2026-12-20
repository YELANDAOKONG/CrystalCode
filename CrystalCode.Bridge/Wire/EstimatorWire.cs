using System.Text.Json;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Estimation;
using CrystalCode.Engine.Sessions;

namespace CrystalCode.Bridge.Wire;

internal static class EstimatorWire
{
    private static string? Read(JsonElement body, string key)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Expected an estimator object.");
        }

        if (!body.TryGetProperty(key, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : throw new ArgumentException(key + " must be a string.");
    }

    internal static EstimatorSelection Selection(JsonElement body) =>
        new(Read(body, "type") ?? throw new ArgumentException("type is required."),
            Read(body, "name"), Read(body, "plugin"));

    internal static TokenEstimate Estimate(CodingSession session, JsonElement body) =>
        session.EstimateTokens(Read(body, "text") ?? throw new ArgumentException("text is required."),
            body.TryGetProperty("estimator", out var value) ? Selection(value) : null,
            Read(body, "provider"), Read(body, "model"));

    internal static void List(Utf8JsonWriter writer, IReadOnlyList<EstimatorSelection> choices)
    {
        writer.WriteStartArray("estimators");
        foreach (var item in choices)
        {
            WriteSelection(writer, item);
        }

        writer.WriteEndArray();
    }

    private static void WriteSelection(Utf8JsonWriter writer, EstimatorSelection choice)
    {
        writer.WriteStartObject();
        writer.WriteString("type", choice.Type);
        if (choice.Name is not null)
        {
            writer.WriteString("name", choice.Name);
        }

        if (choice.Plugin is not null)
        {
            writer.WriteString("plugin", choice.Plugin);
        }

        writer.WriteEndObject();
    }

    internal static void Status(Utf8JsonWriter writer, EstimatorStatus status)
    {
        writer.WritePropertyName("active");
        WriteSelection(writer, status.Active);
        writer.WritePropertyName("configured");
        WriteSelection(writer, status.Configured);
        writer.WritePropertyName("resolved");
        WriteSelection(writer, status.Resolved);
        writer.WriteBoolean("restartRequired", status.RestartRequired);
        writer.WriteString("provider", status.Provider);
        writer.WriteString("model", status.Model);
    }

    internal static void Count(Utf8JsonWriter writer, TokenEstimate result)
    {
        writer.WriteNumber("tokens", result.Tokens);
        writer.WritePropertyName("estimator");
        WriteSelection(writer, result.Estimator);
        writer.WriteString("provider", result.Provider);
        writer.WriteString("model", result.Model);
        writer.WriteBoolean("fallback", result.Fallback);
        writer.WriteBoolean("estimated", true);
    }

    internal static void Statistics(Utf8JsonWriter writer, EstimatorStatistics stats)
    {
        writer.WriteBoolean("supported", stats.Supported);
        writer.WriteNumber("samples", stats.AcceptedSamples + stats.RejectedSamples);
        writer.WriteNumber("acceptedSamples", stats.AcceptedSamples);
        writer.WriteNumber("rejectedSamples", stats.RejectedSamples);
        if (stats.StateVersion is int version)
        {
            writer.WriteNumber("stateVersion", version);
        }

        if (stats.MeanAbsolutePercentageError is double error)
        {
            writer.WriteNumber("meanAbsolutePercentageError", error);
        }

        if (stats.LastUpdated is DateTimeOffset updated)
        {
            writer.WriteString("lastUpdated", updated);
        }
    }
}
