using CrystalCode.Engine.Home;

using Xunit;

namespace CrystalCode.Engine.Tests.Home;

public sealed class WebCredentialStoreTests
{
    [Fact]
    public void Find_ReturnsNullWithoutAFile()
    {
        using var home = new TemporaryHome();
        var store = new WebCredentialStore(home.Home);

        Assert.Null(store.Find("tavily"));
        Assert.Null(store.Problem);
    }

    [Fact]
    public void Find_ReadsAKeyCaseInsensitivelyFromAnOwnerOnlyFile()
    {
        using var home = new TemporaryHome();
        Write(home, """{"Tavily":" sk-test "}""", UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var store = new WebCredentialStore(home.Home);

        Assert.Equal("sk-test", store.Find("tavily"));
        Assert.Null(store.Find("exa"));
        Assert.Null(store.Problem);
    }

    [Fact]
    public void Find_RefusesAFileOtherUsersCanRead()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var home = new TemporaryHome();
        Write(home, """{"tavily":"sk-test"}""", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
        var store = new WebCredentialStore(home.Home);

        Assert.Null(store.Find("tavily"));
        Assert.NotNull(store.Problem);
        Assert.Contains("chmod 600", store.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-test", store.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Find_RefusesAGroupReadableFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var home = new TemporaryHome();
        Write(home, """{"tavily":"sk-test"}""", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        var store = new WebCredentialStore(home.Home);

        Assert.Null(store.Find("tavily"));
        Assert.NotNull(store.Problem);
    }

    [Fact]
    public void Find_ReportsAFileThatIsNotJsonWithoutItsContents()
    {
        using var home = new TemporaryHome();
        Write(home, "sk-secret-not-json", UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var store = new WebCredentialStore(home.Home);

        Assert.Null(store.Find("tavily"));
        Assert.NotNull(store.Problem);
        Assert.DoesNotContain("sk-secret", store.Problem, StringComparison.Ordinal);
    }

    private static void Write(TemporaryHome home, string text, UnixFileMode mode)
    {
        Directory.CreateDirectory(home.Home.Root);
        File.WriteAllText(home.Home.WebCredentialsPath, text);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(home.Home.WebCredentialsPath, mode);
        }
    }
}
