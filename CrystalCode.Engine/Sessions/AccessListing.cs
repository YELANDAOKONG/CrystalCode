using System.Collections.Immutable;

using CrystalCode.Engine.Tools;

namespace CrystalCode.Engine.Sessions;

/// <summary>A null workspace identifies the stored defaults for this workspace.</summary>
public sealed record AccessListing(DirectoryAccess? Workspace, ImmutableArray<DirectoryAccess> Rules)
{
    public const string Scope = "Directory access applies to built-in file tools, not shell or extension process isolation.";
    public const string EmptyDefaults = "No default directories for this workspace.";

    internal string Format()
    {
        if (Workspace is null && Rules.IsEmpty)
        {
            return EmptyDefaults;
        }

        var lines = new List<string>();
        if (Workspace is not null)
        {
            lines.Add($"Workspace  {Workspace.Mode}  {Workspace.Path}");
        }

        var label = Workspace is null ? "Default" : "Access";
        lines.AddRange(Rules.Select(rule => $"{label}  {rule.Mode}  {rule.Path}"));
        if (Workspace is not null)
        {
            lines.Add(Scope);
        }

        return string.Join(Environment.NewLine, lines);
    }
}
