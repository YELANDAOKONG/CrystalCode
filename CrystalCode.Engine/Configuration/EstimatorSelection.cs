namespace CrystalCode.Engine.Configuration;

public sealed record EstimatorSelection(string Type, string? Name = null, string? Plugin = null)
{
    public static EstimatorSelection Classic { get; } = new("builtin", "classic");

    internal static EstimatorSelection Default { get; } = new("builtin", "default");

    internal EstimatorSelection ResolveDefault() => this == Default ? Classic : this;

    internal EstimatorSelection Validate()
    {
        if (this is { Type: "builtin", Name: "default" or "classic" or "heuristic" or "adaptive", Plugin: null }
            or { Type: "auto" or "provider", Name: null, Plugin: null }
            || Type == "plugin" && ValidName(Name) && ValidName(Plugin))
        {
            return this;
        }

        throw new InvalidOperationException("Invalid tokenEstimator selection. Use builtin, plugin, provider or auto.");
    }

    internal static bool ValidName(string? value) =>
        value is { Length: > 0 and <= 128 } && !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    public override string ToString() => Type switch
    {
        "builtin" => Name!,
        "plugin" => $"plugin {Plugin} {Name}",
        _ => Type
    };
}
