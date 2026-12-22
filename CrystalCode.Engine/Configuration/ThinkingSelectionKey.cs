namespace CrystalCode.Engine.Configuration;

/// <summary>
/// Identifies one model for a saved thinking selection. The provider name is
/// normalized and the model id remains opaque, including any slash characters.
/// </summary>
public sealed record ThinkingSelectionKey
{
    public ThinkingSelectionKey(ProviderName provider, string model)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        Provider = provider;
        Model = model.Trim();
    }

    public ProviderName Provider { get; }

    public string Model { get; }

    public override string ToString() => Provider.Value + "/" + Model;
}
