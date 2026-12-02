namespace CrystalCode.Engine.Formatting;

/// <summary>The last outcome recorded for one formatter entry in this session.</summary>
internal enum FormatterResult
{
    NotRun,
    Succeeded,
    Failed,
    TimedOut,
    Unavailable
}
