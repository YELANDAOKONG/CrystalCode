namespace CrystalCode.Engine.Sessions;

/// <summary>Literal message text.</summary>
public sealed record SessionTextPart : SessionContentPart
{
    public SessionTextPart(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
    }

    public string Text { get; }
}
