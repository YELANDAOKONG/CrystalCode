using System.Text.Json;

using Crystal.Tools;

using CrystalCode.Engine.Formatting;
using CrystalCode.Engine.Tests.Tools;
using CrystalCode.Engine.Tools;

using Xunit;

namespace CrystalCode.Engine.Tests.Formatting;

/// <summary>The four file tools format what they wrote and describe the result truthfully.</summary>
public sealed class FormattingToolIntegrationTests
{
    private const string Upper = "tr a-z A-Z < \"$1\" > \"$1.tmp\" && mv \"$1.tmp\" \"$1\"";
    private const string Note = "Formatted with upper. Read the file again before editing it further.";

    [Fact]
    public async Task Edit_FormattedFileGetsTheNoteInsteadOfAnExcerpt()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var workspace = Attach(root, Entry("upper", Upper, ".txt"));
        File.WriteAllText(Path.Combine(root.Path, "a.txt"), "one\ntwo\n");

        var output = await new EditTool(workspace).InvokeAsync(
            Call(EditTool.ToolName, new { path = "a.txt", old_string = "one", new_string = "uno" }));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.Equal("Edited a.txt.\n" + Note, output.Text);
        Assert.Equal("UNO\nTWO\n", File.ReadAllText(Path.Combine(root.Path, "a.txt")));
    }

    [Fact]
    public async Task Edit_UnchangedByTheFormatterKeepsTheExcerpt()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var workspace = Attach(root, Entry("upper", Upper, ".txt"));
        File.WriteAllText(Path.Combine(root.Path, "a.txt"), "ONE\nTWO\n");

        var output = await new EditTool(workspace).InvokeAsync(
            Call(EditTool.ToolName, new { path = "a.txt", old_string = "ONE", new_string = "UNO" }));

        Assert.Equal("Edited a.txt.\nChanged lines:\n     1|UNO\n     2|TWO", output.Text);
    }

    [Fact]
    public async Task Edit_WithoutAFormatterIsUnchanged()
    {
        using var root = new TemporaryWorkspace();
        File.WriteAllText(Path.Combine(root.Path, "a.txt"), "one\ntwo\n");

        var output = await new EditTool(new Workspace(root.Path)).InvokeAsync(
            Call(EditTool.ToolName, new { path = "a.txt", old_string = "one", new_string = "uno" }));

        Assert.Equal("Edited a.txt.\nChanged lines:\n     1|uno\n     2|two", output.Text);
    }

    [Fact]
    public async Task Edit_FailureLineAppearsOnlyWhenReportingIsOn()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        File.WriteAllText(Path.Combine(root.Path, "a.txt"), "one\n");
        var failing = Entry("broken", "exit 4", ".txt");
        var quiet = Attach(root, failing);
        var loud = Attach(root, failing, report: true);
        var edit = new { path = "a.txt", old_string = "one", new_string = "uno" };

        var silent = await new EditTool(quiet).InvokeAsync(Call(EditTool.ToolName, edit));
        File.WriteAllText(Path.Combine(root.Path, "a.txt"), "one\n");
        var reported = await new EditTool(loud).InvokeAsync(Call(EditTool.ToolName, edit));

        Assert.Equal("Edited a.txt.\nChanged lines:\n     1|uno", silent.Text);
        Assert.Equal("Edited a.txt.\nChanged lines:\n     1|uno\nFormatter broken exited with code 4.", reported.Text);
        Assert.Equal(ToolResultStatus.Success, reported.Status);
    }

    [Fact]
    public async Task Write_ShowsTheFormattedFirstLines()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var workspace = Attach(root, Entry("upper", Upper, ".txt"));

        var output = await new WriteTool(workspace).InvokeAsync(
            Call(WriteTool.ToolName, new { path = "new.txt", contents = "abc\n" }));

        Assert.Equal("Created new.txt (4 characters).\n" + Note + "\nFirst lines:\n     1|ABC", output.Text);
    }

    [Fact]
    public async Task MultiEdit_NotesEachFormattedFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var workspace = Attach(root, Entry("upper", Upper, ".txt"));
        File.WriteAllText(Path.Combine(root.Path, "a.txt"), "one\n");
        File.WriteAllText(Path.Combine(root.Path, "b.md"), "one\n");

        var output = await new MultiEditTool(workspace).InvokeAsync(
            Call(
                MultiEditTool.ToolName,
                new
                {
                    files = new[]
                    {
                        new { path = "a.txt", edits = new[] { new { old_string = "one", new_string = "uno" } } },
                        new { path = "b.md", edits = new[] { new { old_string = "one", new_string = "uno" } } }
                    }
                }));

        Assert.Equal(
            "Edited a.txt. Replacements: 1.\n" + Note + "\nEdited b.md. Replacements: 1.",
            output.Text);
        Assert.Equal("uno\n", File.ReadAllText(Path.Combine(root.Path, "b.md")));
    }

    [Fact]
    public async Task ApplyPatch_FormatsAddedUpdatedAndMovedFilesAndSkipsDeletes()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        var workspace = Attach(root, Entry("upper", Upper, ".txt"));
        File.WriteAllText(Path.Combine(root.Path, "u.txt"), "one\ntwo\n");
        File.WriteAllText(Path.Combine(root.Path, "m.txt"), "move\n");
        File.WriteAllText(Path.Combine(root.Path, "d.txt"), "gone\n");
        var patch = string.Join(
            '\n',
            "*** Begin Patch",
            "*** Add File: n.txt",
            "+new",
            "*** Update File: u.txt",
            "@@",
            " one",
            "-two",
            "+deux",
            "*** Update File: m.txt",
            "*** Move to: moved.txt",
            "@@",
            "-move",
            "+moved",
            "*** Delete File: d.txt",
            "*** End Patch");

        var output = await new ApplyPatchTool(workspace).InvokeAsync(
            Call(ApplyPatchTool.ToolName, new { patchText = patch }));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.Equal("NEW\n", File.ReadAllText(Path.Combine(root.Path, "n.txt")));
        Assert.Equal("ONE\nDEUX\n", File.ReadAllText(Path.Combine(root.Path, "u.txt")));
        Assert.Equal("MOVED\n", File.ReadAllText(Path.Combine(root.Path, "moved.txt")));
        Assert.False(File.Exists(Path.Combine(root.Path, "d.txt")));
        Assert.Contains("n.txt:\n" + Note, output.Text, StringComparison.Ordinal);
        Assert.Contains("u.txt:\n" + Note, output.Text, StringComparison.Ordinal);
        Assert.Contains("moved.txt:\n" + Note, output.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("     1|", output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scope_WorkspaceLeavesAWriteOutsideTheRootAlone()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryWorkspace();
        using var outside = new TemporaryWorkspace();
        var workspace = Attach(root, Entry("upper", Upper, ".txt"), scope: FormatterScope.Workspace);
        var target = Path.Combine(outside.Path, "a.txt");

        var output = await new WriteTool(workspace).InvokeAsync(
            Call(WriteTool.ToolName, new { path = target, contents = "abc\n" }));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.Equal("abc\n", File.ReadAllText(target));
        Assert.DoesNotContain("Formatted", output.Text, StringComparison.Ordinal);
    }

    private static Workspace Attach(
        TemporaryWorkspace root,
        FormatterEntry entry,
        bool report = false,
        FormatterScope scope = FormatterScope.All)
    {
        var workspace = new Workspace(root.Path);
        var settings = new FormatterSettings(true, scope, FormatterLineEndings.Preserve, report, [entry]);
        workspace.Formatter = new FileFormatter(workspace, () => settings, _ => { });
        return workspace;
    }

    private static FormatterEntry Entry(string name, string script, string extension) =>
        new(name, ["/bin/sh", "-c", script, "sh", "$FILE"], null, [extension], null, null, true);

    private static ToolCall Call(string name, object arguments) =>
        JsonToolCall("1", name, JsonSerializer.Serialize(arguments));
}
