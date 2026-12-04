using Xunit;

using CrystalCode.Commands;

namespace CrystalCode.Tests.Commands;

public sealed class ShellCompletionTests
{
    [Theory]
    [InlineData("\0", "run")]
    [InlineData("--mode=wo\0run\0", "--mode=work")]
    [InlineData("--form\0run\0你🙂\nTask text\0", "--format")]
    public async Task ReadWordCandidatesAsync_CompletesTheCurrentWord(string request, string expected)
    {
        using var input = new StringReader(request);

        Assert.Contains(expected, await ShellCompletion.ReadWordCandidatesAsync(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\0run")]
    public async Task ReadWordCandidatesAsync_RequiresTerminatedWords(string request)
    {
        using var input = new StringReader(request);

        Assert.Empty(await ShellCompletion.ReadWordCandidatesAsync(input));
    }

    [Fact]
    public async Task ReadWordCandidatesAsync_UsesLiteralHomeAndWorkspaceWordsWithoutInitializingHome()
    {
        var root = Directory.CreateTempSubdirectory("crystal-completion-");
        try
        {
            var home = Path.Combine(root.FullName, "absent home");
            var workspace = root.CreateSubdirectory("你🙂 work's space");
            var mode = workspace.CreateSubdirectory(Path.Combine(".crystal", "modes", "fast"));
            File.WriteAllText(Path.Combine(mode.FullName, "mode.json"),
                """{"enabled":true,"description":"A custom mode","tools":[]}""");
            File.WriteAllText(Path.Combine(mode.FullName, "prompt.md"), "Custom prompt");

            using var input = new StringReader($"fa\0--home={home}\0-w\0{workspace.FullName}\0--mode\0");

            Assert.Equal(["fast"], await ShellCompletion.ReadWordCandidatesAsync(input));
            Assert.False(Directory.Exists(home));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
