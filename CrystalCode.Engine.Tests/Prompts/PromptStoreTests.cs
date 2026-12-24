using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Prompts;
using CrystalCode.Engine.Tests.Home;
using CrystalCode.Engine.Tests.Tools;

using Xunit;

namespace CrystalCode.Engine.Tests.Prompts;

public sealed class PromptStoreTests
{
    [Fact]
    public void Load_UsesBuiltInTextWhenNoFilesExist()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var store = CreateStore(home);

        var prompts = store.Load(workspace.Path);

        Assert.Equal(WorkPrompt.Text, prompts.Work);
        Assert.Equal(PlanPrompt.Text, prompts.Plan);
        Assert.Equal(ApprovalReviewPrompt.SystemText, prompts.Review);
        Assert.Equal(string.Empty, prompts.Instructions);
        Assert.Equal(
            PromptBinder.Apply(WorkPrompt.Text, PromptContext.InstructionsOnly(string.Empty)),
            prompts.WorkSystem);
    }

    [Fact]
    public void Load_HomePromptReplacesBuiltIn()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        WritePrompt(home.Home.PromptsDirectory, "work.md", "home work");
        var store = CreateStore(home);

        var prompts = store.Load(workspace.Path);

        Assert.Equal("home work", prompts.Work);
        Assert.Equal(PlanPrompt.Text, prompts.Plan);
        Assert.Equal("home work", prompts.WorkSystem);
    }

    [Fact]
    public void Load_ProjectPromptWinsOverHome()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        WritePrompt(home.Home.PromptsDirectory, "work.md", "home work");
        WritePrompt(
            Path.Combine(workspace.Path, PromptStore.ProjectDirectoryName, "prompts"),
            "work.md",
            "project work");
        var store = CreateStore(home);

        var prompts = store.Load(workspace.Path);

        Assert.Equal("project work", prompts.Work);
        Assert.Equal(PlanPrompt.Text, prompts.Plan);
    }

    [Fact]
    public void Load_IgnoresEmptyPromptFile()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        WritePrompt(home.Home.PromptsDirectory, "work.md", "home work");
        WritePrompt(
            Path.Combine(workspace.Path, PromptStore.ProjectDirectoryName, "prompts"),
            "work.md",
            "   ");
        var store = CreateStore(home);

        var prompts = store.Load(workspace.Path);

        Assert.Equal("home work", prompts.Work);
    }

    [Fact]
    public void Load_AppendsHomeAndProjectInstructions()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        home.Home.EnsureCreated();
        File.WriteAllText(home.Home.InstructionsPath, "prefer tests");
        Directory.CreateDirectory(Path.Combine(workspace.Path, PromptStore.ProjectDirectoryName));
        File.WriteAllText(
            Path.Combine(workspace.Path, PromptStore.ProjectDirectoryName, "instructions.md"),
            "use the workspace tools");
        File.WriteAllText(Path.Combine(workspace.Path, ".crystal.md"), "this repo is CrystalCode");
        var store = CreateStore(home);

        var prompts = store.Load(workspace.Path);

        Assert.Contains("prefer tests", prompts.WorkSystem, StringComparison.Ordinal);
        Assert.Contains("use the workspace tools", prompts.WorkSystem, StringComparison.Ordinal);
        Assert.Contains("this repo is CrystalCode", prompts.WorkSystem, StringComparison.Ordinal);
        Assert.Contains("## Workspace instructions", prompts.WorkSystem, StringComparison.Ordinal);
        Assert.DoesNotContain("Workspace instructions", prompts.Review, StringComparison.Ordinal);
        Assert.Equal(ApprovalReviewPrompt.SystemText, prompts.Review);
    }

    [Fact]
    public void Load_AppendsAgentsFileWithoutReplacingWorkPrompt()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        File.WriteAllText(Path.Combine(workspace.Path, InstructionNames.Agents), "run tests with dotnet test");
        var store = CreateStore(home);

        var prompts = store.Load(workspace.Path);

        Assert.Equal(WorkPrompt.Text, prompts.Work);
        Assert.Contains("run tests with dotnet test", prompts.WorkSystem, StringComparison.Ordinal);
        Assert.Contains("Instructions from:", prompts.WorkSystem, StringComparison.Ordinal);
        Assert.Equal(ApprovalReviewPrompt.SystemText, prompts.Review);
    }

    [Fact]
    public void Resolve_DisablingProjectRulesKeepsCrystalInstructions()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        home.Home.EnsureCreated();
        File.WriteAllText(home.Home.InstructionsPath, "prefer tests");
        File.WriteAllText(Path.Combine(workspace.Path, ".crystal.md"), "this repo is CrystalCode");
        File.WriteAllText(Path.Combine(workspace.Path, InstructionNames.Agents), "run tests with dotnet test");
        var store = CreateStore(home);

        var prompts = store.Resolve(
            workspace.Path,
            ruleFiles: new RuleFileSettings(globalEnabled: true, projectEnabled: false)).Prompts;

        Assert.Contains("prefer tests", prompts.Instructions, StringComparison.Ordinal);
        Assert.Contains("this repo is CrystalCode", prompts.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("run tests with dotnet test", prompts.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_UsesClaudeWhenAgentsIsAbsent()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        File.WriteAllText(Path.Combine(workspace.Path, InstructionNames.Claude), "follow the existing CLAUDE notes");
        var store = CreateStore(home);

        var prompts = store.Load(workspace.Path);

        Assert.Equal(WorkPrompt.Text, prompts.Work);
        Assert.Contains("follow the existing CLAUDE notes", prompts.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_PrefersAgentsOverClaudeInTheSameDirectory()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        File.WriteAllText(Path.Combine(workspace.Path, InstructionNames.Agents), "agents rules");
        File.WriteAllText(Path.Combine(workspace.Path, InstructionNames.Claude), "claude rules");
        var store = CreateStore(home);

        var prompts = store.Load(workspace.Path);

        Assert.Contains("agents rules", prompts.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("claude rules", prompts.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_CombinesNestedAgentsFilesUpToGitRoot()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        Directory.CreateDirectory(Path.Combine(workspace.Path, ".git"));
        File.WriteAllText(Path.Combine(workspace.Path, InstructionNames.Agents), "root agents");
        var nested = Path.Combine(workspace.Path, "src");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, InstructionNames.Agents), "nested agents");
        var store = CreateStore(home);

        var prompts = store.Load(nested);

        Assert.Contains("nested agents", prompts.Instructions, StringComparison.Ordinal);
        Assert.Contains("root agents", prompts.Instructions, StringComparison.Ordinal);
        Assert.Equal(WorkPrompt.Text, prompts.Work);
    }

    [Fact]
    public void Load_DoesNotWalkPastWorkspaceWhenGitIsMissing()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        File.WriteAllText(Path.Combine(workspace.Path, InstructionNames.Agents), "parent agents");
        var nested = Path.Combine(workspace.Path, "src");
        Directory.CreateDirectory(nested);
        var store = CreateStore(home);

        var prompts = store.Load(nested);

        Assert.DoesNotContain("parent agents", prompts.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_SelectedPartialSetFallsBackToBuiltInPrompts()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var concise = Path.Combine(home.Home.PromptSetsDirectory, "concise");
        WritePrompt(concise, "work.md", "concise work");
        WriteManifest(concise, enabled: false);
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path, "concise");

        Assert.Equal("concise", resolution.PromptSet);
        Assert.Equal("concise work", resolution.Prompts.Work);
        Assert.Equal(PlanPrompt.Text, resolution.Prompts.Plan);
        Assert.Equal(ApprovalReviewPrompt.SystemText, resolution.Prompts.Review);
        Assert.Equal(PromptSource.PromptSet, resolution.WorkSource);
        Assert.Equal(PromptSource.BuiltIn, resolution.PlanSource);
        Assert.Equal(PromptSource.BuiltIn, resolution.ReviewSource);
        Assert.Equal(CompactionPrompt.SystemText, resolution.Prompts.CompactionSystem);
        var imageDefault = ResourceDescriptionPrompt.BuiltIns.Single(prompt => prompt.Kind == ResourceKind.Image);
        var image = resolution.Prompts.ResourceDescriptions.Single(prompt => prompt.Kind == ResourceKind.Image);
        Assert.Equal(imageDefault.SystemTemplate, image.SystemTemplate);
        Assert.Equal(imageDefault.UserTemplate, image.UserTemplate);
        Assert.Equal(["concise"], resolution.AvailableSets);
    }

    [Fact]
    public void Resolve_DirectOverridesWinOverSelectedSet()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var concise = Path.Combine(home.Home.PromptSetsDirectory, "concise");
        WritePrompt(concise, "work.md", "set work");
        WriteManifest(concise, enabled: true);
        WritePrompt(home.Home.PromptsDirectory, "work.md", "home work");
        WritePrompt(
            Path.Combine(workspace.Path, PromptStore.ProjectDirectoryName, "prompts"),
            "work.md",
            "project work");
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path, "concise");

        Assert.Equal("project work", resolution.Prompts.Work);
        Assert.Equal(PromptSource.ProjectOverride, resolution.WorkSource);
    }

    [Fact]
    public void Resolve_HomeOverrideWinsWhenProjectOverrideIsMissing()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var concise = Path.Combine(home.Home.PromptSetsDirectory, "concise");
        WritePrompt(concise, "plan.md", "set plan");
        WriteManifest(concise, enabled: true);
        WritePrompt(home.Home.PromptsDirectory, "plan.md", "home plan");
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path, "concise");

        Assert.Equal("home plan", resolution.Prompts.Plan);
        Assert.Equal(PromptSource.HomeOverride, resolution.PlanSource);
    }

    [Fact]
    public void Resolve_DoesNotDiscoverProjectPromptSets()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        WritePrompt(
            Path.Combine(workspace.Path, ".crystal", "promptsets", "project-only"),
            "work.md",
            "project set work");
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path, "project-only");

        Assert.Equal(PromptSetNames.Default, resolution.PromptSet);
        Assert.Empty(resolution.AvailableSets);
        Assert.Equal(WorkPrompt.Text, resolution.Prompts.Work);
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("was not found", StringComparison.Ordinal));
    }

    [Fact]
    public void Resolve_SkipsEmptyAndInvalidPromptSets()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        WritePrompt(Path.Combine(home.Home.PromptSetsDirectory, "empty"), "work.md", "   ");
        WritePrompt(Path.Combine(home.Home.PromptSetsDirectory, "Bad_Name"), "work.md", "bad");
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path, PromptSetNames.Default);

        Assert.Empty(resolution.AvailableSets);
        Assert.Equal(2, resolution.Notes.Count);
    }

    [Fact]
    public void Resolve_PromptSetAcceptsTxtButPrefersMd()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var directory = Path.Combine(home.Home.PromptSetsDirectory, "concise");
        WritePrompt(directory, "work.txt", "text work");
        WritePrompt(directory, "work.md", "markdown work");
        WritePrompt(directory, "plan.txt", "text plan");
        WriteManifest(directory, enabled: false);
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path, "concise");

        Assert.Equal("markdown work", resolution.Prompts.Work);
        Assert.Equal("text plan", resolution.Prompts.Plan);
    }

    [Fact]
    public void Resolve_SkipsReservedDefaultDirectory()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        WritePrompt(
            Path.Combine(home.Home.PromptSetsDirectory, PromptSetNames.Default),
            "work.md",
            "not virtual");
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path, PromptSetNames.Default);

        Assert.False(PromptSetNames.IsValid(PromptSetNames.Default));
        Assert.True(store.ContainsSet(PromptSetNames.Default));
        Assert.Equal(WorkPrompt.Text, resolution.Prompts.Work);
        Assert.DoesNotContain(PromptSetNames.Default, resolution.AvailableSets);
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("reserved", StringComparison.Ordinal));
    }

    [Fact]
    public void Resolve_AppendsEnabledAttachmentsInListOrder()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var alpha = AttachmentDirectory(home.Home, "alpha");
        var beta = AttachmentDirectory(home.Home, "beta");
        WritePrompt(alpha, "work.md", "ALPHA");
        WritePrompt(beta, "work.md", "BETA");
        WriteManifest(alpha, enabled: true, order: 1);
        WriteManifest(beta, enabled: true, order: 0);
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path);
        var text = resolution.Prompts.ComposeWork(PromptContext.InstructionsOnly(string.Empty));

        Assert.EndsWith("BETA\n\n\nALPHA", text, StringComparison.Ordinal);
        Assert.Equal(["BETA", "ALPHA"], resolution.Prompts.WorkAttachments);
    }

    [Fact]
    public void Resolve_KeepsTrailingNewlinesFromAttachmentFiles()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var alpha = AttachmentDirectory(home.Home, "alpha");
        WritePrompt(alpha, "work.md", "ALPHA\n\n");
        WriteManifest(alpha, enabled: true, order: 0);
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path);
        var text = resolution.Prompts.ComposeWork(PromptContext.InstructionsOnly(string.Empty));

        Assert.EndsWith("ALPHA\n\n", text, StringComparison.Ordinal);
        Assert.Equal(["ALPHA\n\n"], resolution.Prompts.WorkAttachments);
    }

    [Fact]
    public void Resolve_WorkspaceAttachmentReplacesHomeCopy()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var homeAlpha = AttachmentDirectory(home.Home, "alpha");
        var workspaceAlpha = ProjectAttachmentDirectory(workspace.Path, "alpha");
        WritePrompt(homeAlpha, "work.md", "HOME EXTRA");
        WritePrompt(workspaceAlpha, "work.md", "WORKSPACE EXTRA");
        WriteManifest(homeAlpha, enabled: true, order: 0);
        WriteManifest(workspaceAlpha, enabled: true, order: 4);
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path);
        var text = resolution.Prompts.ComposeWork(PromptContext.InstructionsOnly(string.Empty));

        Assert.Contains("WORKSPACE EXTRA", text, StringComparison.Ordinal);
        Assert.DoesNotContain("HOME EXTRA", text, StringComparison.Ordinal);
        Assert.Equal(PromptAttachmentSource.Workspace, resolution.Attachments[0].Source);
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("workspace copy", StringComparison.Ordinal));
    }

    [Fact]
    public void Resolve_DoesNotWalkParentDirectoriesForAttachments()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var child = Path.Combine(workspace.Path, "nested");
        Directory.CreateDirectory(child);
        var parent = ProjectAttachmentDirectory(workspace.Path, "parent-only");
        WritePrompt(parent, "work.md", "FROM PARENT");
        WriteManifest(parent, enabled: true, order: 0);
        var store = CreateStore(home);

        var resolution = store.Resolve(child);

        Assert.DoesNotContain("FROM PARENT", resolution.Prompts.WorkSystem, StringComparison.Ordinal);
        Assert.Empty(resolution.Attachments);
    }

    [Fact]
    public void Resolve_SkipsAMissingModeFileAndExpandsPlaceholders()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var alpha = AttachmentDirectory(home.Home, "alpha");
        WritePrompt(alpha, "plan.md", "PLAN EXTRA");
        WritePrompt(alpha, "review.md", "See {{workspace}}");
        WriteManifest(alpha, enabled: true, order: 0);
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path);
        var context = PromptContext.Create(
            workspace.Path,
            "openai",
            "gpt-4.1",
            "work",
            string.Empty,
            string.Empty);

        Assert.DoesNotContain("PLAN EXTRA", resolution.Prompts.ComposeWork(context), StringComparison.Ordinal);
        Assert.Contains("PLAN EXTRA", resolution.Prompts.ComposePlan(context), StringComparison.Ordinal);
        Assert.Contains(
            workspace.Path,
            resolution.Prompts.ComposeReview(context.WithMode("review")),
            StringComparison.Ordinal);
        Assert.Empty(resolution.Prompts.WorkAttachments);
    }

    [Fact]
    public void Resolve_SkipsAnAttachmentWithoutAManifest()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        WritePrompt(AttachmentDirectory(home.Home, "alpha"), "work.md", "ALPHA");
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path);

        Assert.Equal(WorkPrompt.Text, resolution.Prompts.Work);
        Assert.Empty(resolution.Prompts.WorkAttachments);
        Assert.Empty(resolution.Attachments);
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("prompt.json is missing", StringComparison.Ordinal));
    }

    [Fact]
    public void Resolve_ListsADisabledAttachmentWithoutAppendingIt()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var alpha = AttachmentDirectory(home.Home, "alpha");
        WritePrompt(alpha, "work.md", "ALPHA");
        WriteManifest(alpha, enabled: false);
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path);

        Assert.DoesNotContain("ALPHA", resolution.Prompts.WorkSystem, StringComparison.Ordinal);
        Assert.False(resolution.Attachments[0].Enabled);
        Assert.False(resolution.Attachments[0].Effective);
        Assert.Equal(PromptAttachmentSource.Home, resolution.Attachments[0].Source);
    }

    [Fact]
    public void Resolve_AppendsForcedAttachmentsAfterTheEnabledSet()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var alpha = AttachmentDirectory(home.Home, "alpha");
        var beta = AttachmentDirectory(home.Home, "beta");
        var gamma = ProjectAttachmentDirectory(workspace.Path, "gamma");
        WritePrompt(alpha, "work.md", "ALPHA");
        WritePrompt(beta, "work.md", "BETA");
        WritePrompt(gamma, "work.md", "GAMMA");
        WriteManifest(alpha, enabled: false);
        WriteManifest(beta, enabled: true, order: 0);
        WriteManifest(gamma, enabled: false);
        var store = CreateStore(home);

        var resolution = store.Resolve(
            workspace.Path,
            forcedAttachments: ["gamma", "alpha", "gamma", "beta"]);

        Assert.Equal(["BETA", "GAMMA", "ALPHA"], resolution.Prompts.WorkAttachments);
        Assert.Equal(["beta", "gamma", "alpha"], resolution.Attachments.Where(item => item.Effective).Select(item => item.Name));
        Assert.False(resolution.Attachments.Single(item => item.Name == "alpha").Enabled);
        Assert.True(resolution.Attachments.Single(item => item.Name == "alpha").Effective);
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("Prompt attachment 'gamma' is forced", StringComparison.Ordinal));
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("Prompt attachment 'alpha' is forced", StringComparison.Ordinal));
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("Prompt attachment 'beta' is forced", StringComparison.Ordinal));
        Assert.True(store.ContainsAttachment(workspace.Path, "gamma"));
        Assert.False(store.ContainsAttachment(workspace.Path, "missing"));
    }

    [Fact]
    public void Resolve_DoesNotAppendForcedAttachmentsWhenTheSwitchIsOff()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var alpha = AttachmentDirectory(home.Home, "alpha");
        WritePrompt(alpha, "work.md", "ALPHA");
        WriteManifest(alpha, enabled: false);
        var store = CreateStore(home);

        var resolution = store.Resolve(
            workspace.Path,
            usePromptAttachments: false,
            forcedAttachments: ["alpha"]);

        Assert.Empty(resolution.Prompts.WorkAttachments);
        Assert.False(resolution.Attachments[0].Effective);
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("off for this process", StringComparison.Ordinal));
        Assert.DoesNotContain(
            resolution.Notes,
            note => note.Contains("forced for this process", StringComparison.Ordinal));
    }

    [Fact]
    public void Resolve_NotesAForcedAttachmentThatIsMissing()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path, forcedAttachments: ["alpha"]);

        Assert.Empty(resolution.Prompts.WorkAttachments);
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("Prompt attachment 'alpha' was not found.", StringComparison.Ordinal));
    }

    [Fact]
    public void Resolve_SkipsInvalidAndEmptyAttachmentDirectories()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        WritePrompt(AttachmentDirectory(home.Home, "Bad_Name"), "work.md", "bad");
        WritePrompt(AttachmentDirectory(home.Home, "empty"), "work.md", "   ");
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path);

        Assert.Empty(resolution.Prompts.WorkAttachments);
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("directory name is invalid", StringComparison.Ordinal));
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("no prompt files", StringComparison.Ordinal));
    }

    [Fact]
    public void ContainsSet_RequiresAHomePromptFile()
    {
        using var home = new TemporaryHome();
        var store = CreateStore(home);

        Assert.True(store.ContainsSet(PromptSetNames.Default));
        Assert.False(store.ContainsSet("concise"));

        var concise = Path.Combine(home.Home.PromptSetsDirectory, "concise");
        WritePrompt(concise, "work.md", "custom work");
        Assert.False(store.ContainsSet("concise"));

        WriteManifest(concise, enabled: false);

        Assert.True(store.ContainsSet("concise"));
        Assert.False(store.ContainsSet("Bad_Name"));
    }

    private static string AttachmentDirectory(CrystalHome home, string name) =>
        Path.Combine(home.PromptAttachmentsDirectory, name);

    private static string ProjectAttachmentDirectory(string workspace, string name) =>
        Path.Combine(workspace, PromptStore.ProjectDirectoryName, "prompt-attachments", name);

    private static PromptStore CreateStore(TemporaryHome home) =>
        new(home.Home, InstructionDiscovery.Isolated(home.Home));

    [Fact]
    public void Resolve_UsesTheSingleEnabledPromptSet()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var concise = Path.Combine(home.Home.PromptSetsDirectory, "concise");
        WritePrompt(concise, "work.md", "concise work");
        WriteManifest(concise, enabled: true);
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path);

        Assert.Equal("concise", resolution.PromptSet);
        Assert.Equal("concise work", resolution.Prompts.Work);
        Assert.Contains(resolution.Sets, entry => entry.Name == "concise" && entry.Effective);
    }

    [Fact]
    public void Resolve_UsesDefaultWhenMoreThanOnePromptSetIsEnabled()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var concise = Path.Combine(home.Home.PromptSetsDirectory, "concise");
        var strict = Path.Combine(home.Home.PromptSetsDirectory, "strict");
        WritePrompt(concise, "work.md", "concise work");
        WritePrompt(strict, "work.md", "strict work");
        WriteManifest(concise, enabled: true);
        WriteManifest(strict, enabled: true);
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path);

        Assert.Equal(PromptSetNames.Default, resolution.PromptSet);
        Assert.Equal(WorkPrompt.Text, resolution.Prompts.Work);
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("More than one prompt set is enabled", StringComparison.Ordinal));
        Assert.DoesNotContain(resolution.Sets, entry => entry.Effective);
    }

    [Fact]
    public void Resolve_SkipsAttachmentsWhenTheProcessSwitchIsOff()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var alpha = AttachmentDirectory(home.Home, "alpha");
        WritePrompt(alpha, "work.md", "ALPHA");
        WriteManifest(alpha, enabled: true, order: 0);
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path, promptSetOverride: null, usePromptAttachments: false);

        Assert.DoesNotContain("ALPHA", resolution.Prompts.WorkSystem, StringComparison.Ordinal);
        Assert.Empty(resolution.Prompts.WorkAttachments);
        Assert.True(resolution.Attachments[0].Enabled);
        Assert.False(resolution.Attachments[0].Effective);
        Assert.Contains(
            resolution.Notes,
            note => note.Contains("off for this process", StringComparison.Ordinal));
    }

    [Fact]
    public void Resolve_NamedPromptsFollowSetThenHomeThenProject()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var concise = Path.Combine(home.Home.PromptSetsDirectory, "concise");
        WritePrompt(concise, "compaction.system.md", "set compaction");
        WritePrompt(concise, "image.system.md", "set image");
        WritePrompt(concise, "image.user.md", "set question {{question}}");
        WritePrompt(concise, "review.user.md", "set review {{tool_name}}");
        WritePrompt(concise, "topic.md", "set topic");
        WriteManifest(concise, enabled: true);
        WritePrompt(home.Home.PromptsDirectory, "image.system.md", "home image");
        WritePrompt(
            Path.Combine(workspace.Path, PromptStore.ProjectDirectoryName, "prompts"),
            "compaction.user.md",
            "project compaction user");
        var store = CreateStore(home);

        var prompts = store.Load(workspace.Path);

        Assert.Equal("set compaction", prompts.CompactionSystem);
        Assert.Equal("project compaction user", prompts.CompactionUser);
        var image = prompts.ResourceDescriptions.Single(prompt => prompt.Kind == ResourceKind.Image);
        Assert.Equal("home image", image.SystemTemplate);
        Assert.Equal("set question {{question}}", image.UserTemplate);
        Assert.Equal("set review {{tool_name}}", prompts.ReviewUser);
        Assert.Equal("set topic", prompts.Topic);
        Assert.Equal(WorkPrompt.Text, prompts.Work);
    }

    [Fact]
    public void Resolve_ImageDescriptionFilesAreOverlaysAndPromptAttachments()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var project = new CrystalHome(Path.Combine(workspace.Path, PromptStore.ProjectDirectoryName));
        var store = CreateStore(home);
        var set = Path.Combine(home.Home.PromptSetsDirectory, "image-set");
        WritePrompt(set, "image.system.md", "Set {{mode}}");
        WritePrompt(set, "image.user.txt", "Set {{question}}");
        WriteManifest(set, enabled: true);
        Assert.True(store.ContainsSet("image-set"));
        var selected = store.Load(workspace.Path).ResourceDescriptions.Single(prompt => prompt.Kind == ResourceKind.Image);
        Assert.Equal("Set {{mode}}", selected.SystemTemplate);
        Assert.Equal("Set {{question}}", selected.UserTemplate);

        WritePrompt(home.Home.PromptsDirectory, "image.system.md", "Home {{mode}}");
        WritePrompt(home.Home.PromptsDirectory, "image.user.md", "Home {{question}}");
        WritePrompt(home.Home.PromptsDirectory, "image.user.txt", "Lower priority text file");
        var homeOverride = store.Load(workspace.Path).ResourceDescriptions.Single(prompt => prompt.Kind == ResourceKind.Image);
        Assert.Equal("Home {{mode}}", homeOverride.SystemTemplate);
        Assert.Equal("Home {{question}}", homeOverride.UserTemplate);
        WritePrompt(project.PromptsDirectory, "image.system.txt", "Project {{mode}}");
        WritePrompt(project.PromptsDirectory, "image.user.md", "Project {{question}}");

        var only = AttachmentDirectory(home.Home, "image-only");
        WritePrompt(only, "image.system.md", "Image-only attachment");
        WriteManifest(only, enabled: true);
        Assert.True(store.ContainsAttachment(workspace.Path, "image-only"));

        var mixed = AttachmentDirectory(project, "mixed");
        WritePrompt(mixed, "work.md", "Work attachment");
        WritePrompt(mixed, "image.system.md", "Appended system");
        WritePrompt(mixed, "image.user.txt", "Appended user");
        WriteManifest(mixed, enabled: false);
        Assert.True(store.ContainsAttachment(workspace.Path, "mixed"));

        var resolution = store.Resolve(workspace.Path, forcedAttachments: ["image-only", "mixed"]);
        Assert.Equal("Work attachment", Assert.Single(resolution.Prompts.WorkAttachments));
        var image = resolution.Prompts.ResourceDescriptions.Single(prompt => prompt.Kind == ResourceKind.Image);
        Assert.Equal(new[] { "Image-only attachment", "Appended system" }, image.SystemAttachments);
        Assert.Equal(new[] { "Appended user" }, image.UserAttachments);
        Assert.Equal(
            "Project image\n\n\nImage-only attachment\n\n\nAppended system",
            image.ComposeSystem(PromptContext.InstructionsOnly(string.Empty)));
        Assert.Equal("Project Question: details\n\n\nAppended user", image.ComposeUser("details"));
    }

    [Theory]
    [InlineData(ResourceKind.Image, "image")]
    [InlineData(ResourceKind.Audio, "audio")]
    [InlineData(ResourceKind.Video, "video")]
    [InlineData(ResourceKind.Document, "document")]
    public void Resolve_ResourceDescriptionOverridesAndAttachments(ResourceKind kind, string name)
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var project = new CrystalHome(Path.Combine(workspace.Path, PromptStore.ProjectDirectoryName));
        var store = CreateStore(home);
        var context = PromptContext.InstructionsOnly(string.Empty);
        var defaults = store.Load(workspace.Path).ResourceDescriptions.Single(prompt => prompt.Kind == kind);
        Assert.Contains("Crystal Code", defaults.ComposeSystem(context), StringComparison.Ordinal);
        Assert.Equal($"Describe this {name}.", defaults.ComposeUser(" "));

        var set = Path.Combine(home.Home.PromptSetsDirectory, "resource");
        WritePrompt(set, $"{name}.system.md", "Set {{mode}}");
        WritePrompt(set, $"{name}.user.md", "Set {{question}}");
        WriteManifest(set, enabled: true);
        var selected = store.Load(workspace.Path).ResourceDescriptions.Single(prompt => prompt.Kind == kind);
        Assert.Equal($"Set {name}", selected.ComposeSystem(context));
        Assert.Equal($"Set Describe this {name}.", selected.ComposeUser(null));

        WritePrompt(home.Home.PromptsDirectory, $"{name}.system.md", "Home {{mode}}");
        var homeOverride = store.Load(workspace.Path).ResourceDescriptions.Single(prompt => prompt.Kind == kind);
        Assert.Equal($"Home {name}", homeOverride.ComposeSystem(context));

        WritePrompt(project.PromptsDirectory, $"{name}.system.md", "Project {{mode}}");
        WritePrompt(project.PromptsDirectory, $"{name}.user.txt", "Project {{question}}");

        var homeAttachment = AttachmentDirectory(home.Home, "earlier");
        WritePrompt(homeAttachment, $"{name}.system.md", "Displaced home copy");
        WriteManifest(homeAttachment, enabled: true, order: 0);
        var earlier = AttachmentDirectory(project, "earlier");
        WritePrompt(earlier, $"{name}.system.txt", "Earlier {{mode}}\n");
        WriteManifest(earlier, enabled: true, order: 1);
        var later = AttachmentDirectory(home.Home, "later");
        WritePrompt(later, $"{name}.system.md", "Later {{mode}}");
        WriteManifest(later, enabled: true, order: 2);
        var forced = AttachmentDirectory(home.Home, "forced");
        WritePrompt(forced, $"{name}.user.md", "Forced {{resource_kind}}: {{resource_question}}");
        WriteManifest(forced, enabled: false);

        var resolution = store.Resolve(workspace.Path, forcedAttachments: ["forced"]);
        var prompt = resolution.Prompts.ResourceDescriptions.Single(prompt => prompt.Kind == kind);
        Assert.Equal($"Project {name}\n\n\nEarlier {name}\n\n\n\nLater {name}", prompt.ComposeSystem(context));
        Assert.Equal(
            "Project Question: exact {{question}}\n\n\nForced " + name + ": exact {{question}}",
            prompt.ComposeUser("  exact {{question}}  "));

        var disabled = store.Resolve(workspace.Path, usePromptAttachments: false);
        var withoutAttachments = disabled.Prompts.ResourceDescriptions.Single(prompt => prompt.Kind == kind);
        Assert.Equal($"Project {name}", withoutAttachments.ComposeSystem(context));
        Assert.Equal($"Project Describe this {name}.", withoutAttachments.ComposeUser(null));
    }

    [Theory]
    [InlineData(PromptNames.ReviewUser)]
    [InlineData(PromptNames.ReviewExtended)]
    [InlineData(PromptNames.ReviewExtendedUser)]
    [InlineData(PromptNames.Topic)]
    [InlineData(PromptNames.PursueUser)]
    [InlineData(PromptNames.PursueContinue)]
    [InlineData(PromptNames.CompactionSystem)]
    [InlineData(PromptNames.CompactionUser)]
    public void Resolve_DiscoversAttachmentsWithOnlyOneNamedTemplate(string stem)
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var homeCopy = AttachmentDirectory(home.Home, "extra");
        WritePrompt(homeCopy, "work.md", "Home work");
        WriteManifest(homeCopy, enabled: true);
        var projectCopy = ProjectAttachmentDirectory(workspace.Path, "extra");
        WritePrompt(projectCopy, stem + ".txt", "Project attachment\n");
        WriteManifest(projectCopy, enabled: false);
        var store = CreateStore(home);

        var resolution = store.Resolve(workspace.Path);
        var entry = Assert.Single(resolution.Attachments);
        Assert.Equal(PromptAttachmentSource.Workspace, entry.Source);
        Assert.False(entry.Effective);
        Assert.Empty(resolution.Prompts.WorkAttachments);
        Assert.Empty(resolution.Prompts.AttachmentsFor(stem));

        var forced = store.Resolve(workspace.Path, forcedAttachments: ["extra"]);
        Assert.True(Assert.Single(forced.Attachments).Effective);
        Assert.Equal("Project attachment\n", Assert.Single(forced.Prompts.AttachmentsFor(stem)));

        var disabled = store.Resolve(workspace.Path, usePromptAttachments: false, forcedAttachments: ["extra"]);
        Assert.Empty(disabled.Prompts.AttachmentsFor(stem));
    }

    [Fact]
    public void Resolve_ExtendedReviewPromptsFollowSetThenHomeThenProject()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var concise = Path.Combine(home.Home.PromptSetsDirectory, "concise");
        WritePrompt(concise, "review.extended.md", "set extended");
        WritePrompt(concise, "review.extended.user.md", "set extended user");
        WriteManifest(concise, enabled: true);
        WritePrompt(
            Path.Combine(workspace.Path, PromptStore.ProjectDirectoryName, "prompts"),
            "review.extended.user.md",
            "project extended user {{primary_review}}");
        var store = CreateStore(home);

        var prompts = store.Load(workspace.Path);
        using var emptyHome = new TemporaryHome();
        using var emptyWorkspace = new TemporaryWorkspace();
        var defaults = CreateStore(emptyHome).Load(emptyWorkspace.Path);

        Assert.Equal("set extended", prompts.ReviewExtended);
        Assert.Equal("project extended user {{primary_review}}", prompts.ReviewExtendedUser);
        Assert.Equal(ExtendedApprovalPrompt.SystemText, defaults.ReviewExtended);
        Assert.Equal(ExtendedApprovalPrompt.UserTemplate, defaults.ReviewExtendedUser);
    }

    [Fact]
    public void Resolve_AgentPromptsAreIndependentOfWorkAndPlan()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var set = Path.Combine(home.Home.PromptSetsDirectory, "concise");
        WritePrompt(Path.Combine(set, "agents"), "general.md", "set general");
        WritePrompt(Path.Combine(set, "agents"), "plan.md", "set plan");
        WriteManifest(set, enabled: true);
        WritePrompt(Path.Combine(home.Home.PromptsDirectory, "agents"), "general.md", "home general");
        WritePrompt(home.Home.PromptsDirectory, "work.md", "home work");
        WritePrompt(
            Path.Combine(workspace.Path, PromptStore.ProjectDirectoryName, "prompts", "agents"),
            "work.md",
            "project work agent");
        var attachment = AttachmentDirectory(home.Home, "rules");
        WritePrompt(Path.Combine(attachment, "agents"), "general.md", "attached general");
        WritePrompt(attachment, "work.md", "attached work");
        WriteManifest(attachment, enabled: true, order: 0);
        var store = CreateStore(home);

        var prompts = store.Resolve(workspace.Path).Prompts;
        var context = PromptContext.InstructionsOnly(string.Empty);

        Assert.Equal("home general", prompts.AgentGeneral);
        Assert.Equal("project work agent", prompts.AgentWork);
        Assert.Equal("set plan", prompts.AgentPlan);
        Assert.Equal("home work", prompts.Work);
        Assert.Equal(["attached general"], prompts.AgentGeneralAttachments);
        Assert.Empty(prompts.AgentWorkAttachments);
        Assert.Contains("attached general", prompts.ComposeAgentGeneral(context), StringComparison.Ordinal);
        Assert.DoesNotContain("attached work", prompts.ComposeAgentGeneral(context), StringComparison.Ordinal);
        Assert.DoesNotContain("home general", prompts.ComposeWork(context), StringComparison.Ordinal);
        Assert.Contains("attached work", prompts.ComposeWork(context), StringComparison.Ordinal);
    }

    private static void WritePrompt(string directory, string fileName, string text)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, fileName), text);
    }

    private static void WriteManifest(string directory, bool enabled, int? order = null)
    {
        Directory.CreateDirectory(directory);
        var orderLine = order is int value ? ",\n  \"order\": " + value : string.Empty;
        File.WriteAllText(
            Path.Combine(directory, "prompt.json"),
            "{\n  \"enabled\": " + (enabled ? "true" : "false") + orderLine + "\n}\n");
    }
}
