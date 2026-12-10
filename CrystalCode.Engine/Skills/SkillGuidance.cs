using System.Net;

namespace CrystalCode.Engine.Skills;

/// <summary>
/// Host-owned available-skill text. Not an overlay file.
/// </summary>
public static class SkillGuidance
{
    internal const string Instructions =
        "Skills provide specialized instructions and workflows for specific tasks.\n"
        + "When a task matches a skill's description, load it with the skill tool before you start the work and follow it.";

    public static string Render(SkillCatalog catalog) =>
        Format(RenderAvailableSkills(catalog));

    internal static string Format(string availableSkills) => Instructions + "\n" + availableSkills;

    internal static string RenderAvailableSkills(SkillCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (catalog.Count == 0)
        {
            return "No skills are currently available.";
        }

        var lines = new List<string> { "<available_skills>" };
        foreach (var skill in catalog.Items)
        {
            lines.Add("  <skill>");
            lines.Add($"    <name>{Escape(skill.Name)}</name>");
            lines.Add($"    <description>{Escape(skill.Description)}</description>");
            lines.Add("  </skill>");
        }

        lines.Add("</available_skills>");
        return string.Join('\n', lines);
    }

    private static string Escape(string value) => WebUtility.HtmlEncode(value);
}
