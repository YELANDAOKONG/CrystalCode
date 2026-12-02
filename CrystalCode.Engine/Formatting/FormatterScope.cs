namespace CrystalCode.Engine.Formatting;

/// <summary>Which files a formatter may touch after a file tool writes them.</summary>
public enum FormatterScope
{
    /// <summary>Files inside the workspace root only.</summary>
    Workspace,

    /// <summary>Any file a file tool wrote, including session-authorized directories outside the workspace.</summary>
    All
}
