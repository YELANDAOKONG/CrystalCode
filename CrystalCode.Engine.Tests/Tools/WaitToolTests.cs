using System.Diagnostics;
using System.Text.Json;

using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Tests.Tools.Questions;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.External;
using CrystalCode.Engine.Tools.Todos;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools;

public sealed class WaitToolTests
{
    [Fact]
    public void Definition_RequiresIntegerDurationAndBooleanUnit()
    {
        var input = Assert.IsType<JsonToolInput>(new WaitTool().Definition.Input);
        var properties = input.Schema.GetProperty("properties");
        Assert.Equal("integer", properties.GetProperty("duration").GetProperty("type").GetString());
        Assert.Equal(0, properties.GetProperty("duration").GetProperty("minimum").GetInt32());
        Assert.Equal("boolean", properties.GetProperty("isMilliseconds").GetProperty("type").GetString());
        Assert.Equal(["duration", "isMilliseconds"],
            input.Schema.GetProperty("required").EnumerateArray().Select(value => value.GetString()));
    }

    [Theory]
    [InlineData(0, false, "Waited 0 seconds.", 0)]
    [InlineData(0, true, "Waited 0 milliseconds.", 0)]
    [InlineData(1, true, "Waited 1 millisecond.", 0)]
    [InlineData(1, false, "Waited 1 second.", 900)]
    public async Task InvokeAsync_WaitsForRequestedDuration(
        int duration, bool milliseconds, string expected, int minimumElapsedMilliseconds)
    {
        var stopwatch = Stopwatch.StartNew();
        var output = await new WaitTool().InvokeAsync(Call(duration, milliseconds));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.Equal(expected, output.Text);
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(minimumElapsedMilliseconds));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("{\"duration\":-1,\"isMilliseconds\":true}")]
    [InlineData("{\"duration\":1.5,\"isMilliseconds\":true}")]
    [InlineData("{\"duration\":2147483648,\"isMilliseconds\":true}")]
    [InlineData("{\"duration\":\"1\",\"isMilliseconds\":true}")]
    [InlineData("{\"duration\":1}")]
    [InlineData("{\"isMilliseconds\":true}")]
    [InlineData("{\"duration\":null,\"isMilliseconds\":false}")]
    [InlineData("{\"duration\":1,\"isMilliseconds\":null}")]
    [InlineData("{\"duration\":1,\"isMilliseconds\":\"true\"}")]
    [InlineData("{\"duration\":1,\"isMilliseconds\":1}")]
    public async Task InvokeAsync_RejectsInvalidArguments(string arguments)
    {
        var output = await new WaitTool().InvokeAsync(JsonToolCall("1", "wait", arguments));
        Assert.Equal(ToolResultStatus.Failure, output.Status);
    }

    [Theory]
    [InlineData(601, false)]
    [InlineData(600001, true)]
    [InlineData(int.MaxValue, false)]
    [InlineData(int.MaxValue, true)]
    public async Task InvokeAsync_RejectsRequestsAboveFixedLimit(int duration, bool milliseconds)
    {
        var output = await new WaitTool().InvokeAsync(Call(duration, milliseconds));
        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Contains("600 seconds", output.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(600, false)]
    [InlineData(600000, true)]
    public async Task InvokeAsync_AllowsExactLimitAndCancelsDuringWait(int duration, bool milliseconds)
    {
        using var cancellation = new CancellationTokenSource();
        var pending = new WaitTool().InvokeAsync(Call(duration, milliseconds), cancellation.Token).AsTask();
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task InvokeAsync_HonorsAlreadyCancelledToken()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new WaitTool().InvokeAsync(Call(0, false), cancellation.Token).AsTask());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Catalog_RegistersAndDisablesWait(bool plan)
    {
        using var root = new TemporaryWorkspace();
        var workspace = new Workspace(root.Path);
        var todos = new TodoList();
        var prompt = new FixedUserPrompt("ok");
        var catalog = plan
            ? WorkspaceCatalog.CreatePlan(workspace, todos, prompt)
            : WorkspaceCatalog.CreateWork(workspace, todos, prompt);
        Assert.IsType<WaitTool>(catalog.Find("wait"));
        var disabled = plan
            ? WorkspaceCatalog.CreatePlan(workspace, todos, prompt, disabledBuiltInTools: ["wait"])
            : WorkspaceCatalog.CreateWork(workspace, todos, prompt, disabledBuiltInTools: ["wait"]);
        Assert.Null(disabled.Find("wait"));
        Assert.True(ExternalToolNames.IsReserved("wait"));
    }

    [Fact]
    public void Classify_UsesLowRiskWorkspaceApproval()
    {
        using var root = new TemporaryWorkspace();
        var classification = new ToolClassifier(new Workspace(root.Path)).Classify(Call(1, true));
        Assert.Equal(Risk.Read, classification.Risk);
        Assert.Equal(Authority.Workspace, classification.Authority);
    }

    [Theory]
    [InlineData(true, "Wait  5 ms")]
    [InlineData(false, "Wait  5 s")]
    public void Summary_DisplaysUnit(bool milliseconds, string expected) =>
        Assert.Equal(expected, ToolCallSummary.Text("wait", Call(5, milliseconds).Arguments));

    private static ToolCall Call(int duration, bool milliseconds) =>
        JsonToolCall("1", "wait", JsonSerializer.Serialize(new
        {
            duration,
            isMilliseconds = milliseconds
        }));
}
