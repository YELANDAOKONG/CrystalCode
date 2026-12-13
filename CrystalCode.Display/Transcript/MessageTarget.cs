namespace CrystalCode.Display.Transcript;

/// <summary>Visible extent of one complete message, including a folded user preview.</summary>
internal sealed record MessageTarget(TranscriptEntry Entry, int Row, int Height)
{
    internal bool Contains(int row) => row >= Row && row < Row + Height;
}
