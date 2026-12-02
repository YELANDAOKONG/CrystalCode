using System.Text.Json;

namespace CrystalCode.Providers.Protocol;

internal static class ModelOptionsGuard
{
    /// <summary>
    /// Built-in adapters read nothing from model options. Request fields
    /// belong in the model's <c>body</c> overlay.
    /// </summary>
    public static void RequireNone(JsonElement modelOptions)
    {
        if (modelOptions.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Model options must be a JSON object.", nameof(modelOptions));
        }

        foreach (var property in modelOptions.EnumerateObject())
        {
            throw new ArgumentException(
                $"The adapter does not accept model option '{property.Name}'. "
                + "Put request fields in the model's body object instead.",
                nameof(modelOptions));
        }
    }
}
