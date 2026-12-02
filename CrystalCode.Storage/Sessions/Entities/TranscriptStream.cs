namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>Which of a session's two transcripts a row belongs to.</summary>
public enum TranscriptStream
{
    /// <summary>The compacted model context.</summary>
    Live = 0,

    /// <summary>The operator history, never compacted.</summary>
    Archive = 1
}
