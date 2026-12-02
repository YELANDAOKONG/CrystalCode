namespace CrystalCode.Engine.Formatting;

/// <summary>What happens to a file's line endings when a formatter changes it.</summary>
public enum FormatterLineEndings
{
    /// <summary>The result uses the line ending the file had before formatting.</summary>
    Preserve,

    /// <summary>The result keeps whatever the formatter wrote.</summary>
    Formatter
}
