using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions;

/// <summary>References an attachment held by the session.</summary>
public sealed record SessionAttachmentPart : SessionContentPart
{
    public SessionAttachmentPart(ResourceKind kind, int number)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        if (!ResourceKinds.All.Contains(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown attachment kind.");
        }

        Kind = kind;
        Number = number;
    }

    public ResourceKind Kind { get; }

    public int Number { get; }
}
