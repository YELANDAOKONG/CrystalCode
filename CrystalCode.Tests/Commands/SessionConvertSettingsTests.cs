using CrystalCode.Commands;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Tests.Commands;

[Collection(ConsoleStateCollection.Name)]
public sealed class SessionConvertSettingsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("text")]
    [InlineData("TEXT")]
    public void Validate_AcceptsRichDefaultAndTextFormat(string? format)
    {
        var settings = new SessionConvertSettings
        {
            From = "json",
            To = "sqlite",
            Format = format
        };

        Assert.True(settings.Validate().Successful);
    }

    [Fact]
    public void Validate_RejectsUnsupportedFormat()
    {
        var settings = new SessionConvertSettings
        {
            From = "json",
            To = "sqlite",
            Format = "json"
        };

        Assert.False(settings.Validate().Successful);
    }

    [Fact]
    public void Validate_RejectsTheSameBackendAfterNormalizingBothOptions()
    {
        var settings = new SessionConvertSettings { From = "json", To = " JSON " };

        var result = settings.Validate();

        Assert.False(result.Successful);
        Assert.Equal("--from and --to must differ.", result.Message);
    }

    [Fact]
    public async Task Execute_TextFormatPrintsPerSessionProgressAndSummary()
    {
        using var homeDirectory = new TemporaryDirectory("crystal-session-convert-");
        var home = new CrystalHome(homeDirectory.Root);
        var source = new SessionStore(home, new SessionStorageOptions(SessionStorageKind.Json));
        source.Save(new SessionDocument
        {
            Id = "session-one",
            Workspace = homeDirectory.Root,
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "hello" }]
        });

        var output = new StringWriter();
        var previousOutput = Console.Out;
        try
        {
            Console.SetOut(output);
            var result = await new SessionConvertCommand().ExecuteAsync(
                null!,
                new SessionConvertSettings
                {
                    Home = homeDirectory.Root,
                    From = "json",
                    To = "sqlite",
                    Format = "text"
                },
                CancellationToken.None);

            Assert.Equal(0, result);
        }
        finally
        {
            Console.SetOut(previousOutput);
        }

        Assert.Contains("Converting session 1/1: session-one", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Converted 1; skipped 0.", output.ToString(), StringComparison.Ordinal);
    }
}
