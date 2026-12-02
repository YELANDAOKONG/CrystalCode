using CrystalCode.Engine.Formatting;
using CrystalCode.Plugins.Formatting;
using CrystalCode.Plugins.Formatting.Interfaces;

using Xunit;

namespace CrystalCode.Engine.Tests.Formatting;

public sealed class PluginFormatterAdmissionTests
{
    [Fact]
    public void Add_AdmitsValidFormattersAndLowercasesExtensions()
    {
        var registrations = new List<PluginFormatterRegistration>();
        var notes = new List<string>();

        PluginFormatterAdmission.Add("one", [new Fake("Roslyn", ".CS", ".Csx")], registrations, notes);

        var item = Assert.Single(registrations);
        Assert.Equal("one", item.DirectoryName);
        Assert.Equal([".cs", ".csx"], item.Extensions);
        Assert.Empty(notes);
    }

    [Fact]
    public void Add_FirstRegistrationWinsADuplicateNameWithoutCase()
    {
        var registrations = new List<PluginFormatterRegistration>();
        var notes = new List<string>();

        PluginFormatterAdmission.Add("one", [new Fake("fmt", ".a")], registrations, notes);
        PluginFormatterAdmission.Add("two", [new Fake("FMT", ".b")], registrations, notes);

        Assert.Equal("one", Assert.Single(registrations).DirectoryName);
        Assert.Equal(["Plugin 'two' omitted duplicate formatter 'FMT'."], notes);
    }

    [Theory]
    [InlineData("", ".a")]
    [InlineData("bad name", ".a")]
    [InlineData("fmt")]
    [InlineData("fmt", "a")]
    [InlineData("fmt", ".")]
    [InlineData("fmt", ".a/b")]
    public void Add_RejectsInvalidNamesAndExtensions(string name, params string[] extensions)
    {
        var registrations = new List<PluginFormatterRegistration>();
        var notes = new List<string>();

        PluginFormatterAdmission.Add("one", [new Fake(name, extensions)], registrations, notes);

        Assert.Empty(registrations);
        Assert.Equal(["Plugin 'one' omitted a formatter with an invalid name or extensions."], notes);
    }

    [Fact]
    public void Add_ThrowingRegistrationIsOmittedWithoutTheExceptionText()
    {
        var registrations = new List<PluginFormatterRegistration>();
        var notes = new List<string>();

        PluginFormatterAdmission.Add("one", [new Throwing()], registrations, notes);

        Assert.Empty(registrations);
        Assert.Equal(["Plugin 'one' omitted a formatter because registration failed."], notes);
    }

    private sealed class Fake(string name, params string[] extensions) : IPluginFormatter
    {
        public string Name { get; } = name;

        public IReadOnlyList<string> Extensions { get; } = extensions;

        public Task<string?> FormatAsync(PluginFormatRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);
    }

    private sealed class Throwing : IPluginFormatter
    {
        public string Name => throw new InvalidOperationException("secret");

        public IReadOnlyList<string> Extensions => [".a"];

        public Task<string?> FormatAsync(PluginFormatRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);
    }
}
