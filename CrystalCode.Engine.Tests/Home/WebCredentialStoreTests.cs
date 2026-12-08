using CrystalCode.Engine.Home;

using Xunit;

namespace CrystalCode.Engine.Tests.Home;

public sealed class WebCredentialStoreTests
{
    [Fact]
    public void Find_ReturnsNullWithoutAFile()
    {
        using var home = new TemporaryHome();

        Assert.Null(new WebCredentialStore(home.Home).Find("tavily"));
    }

    [Fact]
    public void Find_ReadsAKeyCaseInsensitively()
    {
        using var home = new TemporaryHome();
        Write(home, """{"Tavily":" sk-test "}""");
        var store = new WebCredentialStore(home.Home);

        Assert.Equal("sk-test", store.Find("tavily"));
        Assert.Null(store.Find("exa"));
    }

    [Fact]
    public void Find_DoesNotJudgeThePermissionsOfAnOperatorEditedFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var home = new TemporaryHome();
        Write(home, """{"tavily":"sk-test"}""");
        File.SetUnixFileMode(
            home.Home.WebCredentialsPath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        Assert.Equal("sk-test", new WebCredentialStore(home.Home).Find("tavily"));
    }

    [Fact]
    public void Find_TreatsAFileThatIsNotJsonAsHavingNoKey()
    {
        using var home = new TemporaryHome();
        Write(home, "sk-secret-not-json");

        Assert.Null(new WebCredentialStore(home.Home).Find("tavily"));
    }

    private static void Write(TemporaryHome home, string text)
    {
        Directory.CreateDirectory(home.Home.Root);
        File.WriteAllText(home.Home.WebCredentialsPath, text);
    }
}
