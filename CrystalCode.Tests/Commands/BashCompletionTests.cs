using CrystalCode.Commands;

using Xunit;

namespace CrystalCode.Tests.Commands;

public sealed class BashCompletionTests
{
    [Fact]
    public void CompleteLine_ReturnsRootCommandsAndOptionNames()
    {
        var commands = BashCompletion.CompleteLine("crystal ", "crystal ".Length);
        var options = BashCompletion.CompleteLine("crystal --prov", "crystal --prov".Length);

        Assert.Contains("run", commands);
        Assert.Contains("plugins", commands);
        Assert.Contains("--provider", options);
    }

    [Fact]
    public void CompleteLine_CompletesDeclaredEnumValues()
    {
        var candidates = BashCompletion.CompleteLine("crystal --approval-model ", "crystal --approval-model ".Length);

        Assert.Contains("ON", candidates);
        Assert.Contains("OFF", candidates);
    }

    [Fact]
    public void CompleteLine_CompletesNestedCommandsAndCommandOptions()
    {
        var commands = BashCompletion.CompleteLine("crystal plugins ", "crystal plugins ".Length);
        var options = BashCompletion.CompleteLine("crystal plugins list --", "crystal plugins list --".Length);

        Assert.Contains("list", commands);
        Assert.Contains("--home", options);
    }

    [Fact]
    public void CompleteLine_CompletesOnlyEnabledCustomModes()
    {
        var home = Path.Combine(Path.GetTempPath(), "crystal-completion-" + Guid.NewGuid().ToString("N"));
        var modes = Path.Combine(home, "modes");
        Directory.CreateDirectory(Path.Combine(modes, "fast"));
        Directory.CreateDirectory(Path.Combine(modes, "disabled"));
        File.WriteAllText(Path.Combine(modes, "fast", "mode.json"), "{\"enabled\":true}");
        File.WriteAllText(Path.Combine(modes, "disabled", "mode.json"), "{\"enabled\":false}");
        var line = $"crystal --home {home} --mode ";

        try
        {
            var candidates = BashCompletion.CompleteLine(line, line.Length);

            Assert.Contains("fast", candidates);
            Assert.DoesNotContain("disabled", candidates);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }
}
