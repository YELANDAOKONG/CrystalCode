using CrystalCode.Display.Transcript;
using Spectre.Console;
using Xunit;

namespace CrystalCode.Display.Tests.Transcript;

public sealed class TranscriptVisibilityTests
{
    [Fact]
    public void Layout_HiddenCall_VisibleEffectsStillShareOneToggle()
    {
        var log = new TranscriptLog { VerboseCalls = false };
        log.Configure(new(ToolGrouping: "each", Tools: "off"));
        log.Add(TranscriptKind.Tool, "private arguments", toolName: "read", callId: "a");
        log.Add(TranscriptKind.Approval, "", new Text("policy pass"), callId: "a");
        log.Add(TranscriptKind.Approval, "", new Text("review pass"), review: true, callId: "a");
        log.Add(TranscriptKind.Result, "file content", toolName: "read", callId: "a");

        var expanded = TextOf(log);
        Assert.DoesNotContain("private arguments", expanded);
        Assert.Contains("policy pass", expanded);
        Assert.Contains("review pass", expanded);
        Assert.Contains("file content", expanded);
        log.Toggle(Assert.Single(log.Targets));
        var folded = TextOf(log);
        Assert.DoesNotContain("private arguments", folded);
        Assert.DoesNotContain("policy pass", folded);
        Assert.DoesNotContain("review pass", folded);
        Assert.DoesNotContain("file content", folded);

        log.VerboseApprovals = false;
        log.VerboseTools = false;
        log.Toggle(Assert.Single(log.Targets));
        var filtered = TextOf(log);
        Assert.Contains("review pass", filtered);
        Assert.DoesNotContain("policy pass", filtered);
        Assert.DoesNotContain("file content", filtered);
        log.VerboseReview = false;
        Assert.Empty(log.BuildLines(80));
        Assert.Empty(log.Targets);
        log.VerboseApprovals = true;
        Assert.Contains("policy pass", TextOf(log));
        Assert.DoesNotContain("review pass", TextOf(log));
    }

    [Fact]
    public void Layout_LateApprovalAndInterleavedNotice_LinkOnlyByCallId()
    {
        var log = new TranscriptLog();
        log.Configure(new(ToolGrouping: "each", Tools: "off", Process: "off"));
        log.Add(TranscriptKind.Tool, "first", callId: "a");
        log.Add(TranscriptKind.Tool, "second", callId: "b");
        log.Add(TranscriptKind.Note, "independent notice");
        log.Add(TranscriptKind.Result, "second output", callId: "b");
        log.Add(TranscriptKind.Result, "first output", callId: "a");
        log.Add(TranscriptKind.Assistant, "final answer");
        log.Add(TranscriptKind.Approval, "", new Text("first pass"), callId: "a");
        log.Add(TranscriptKind.Note, "first annotation", callId: "a");
        log.Add(TranscriptKind.Approval, "", new Text("second pass"), callId: "b");
        Assert.Contains("first pass", TextOf(log));
        log.Toggle(log.Targets.First());
        var folded = TextOf(log);
        Assert.DoesNotContain("first output", folded);
        Assert.DoesNotContain("first pass", folded);
        Assert.DoesNotContain("first annotation", folded);
        Assert.Contains("second output", folded);
        Assert.Contains("second pass", folded);
        Assert.Contains("independent notice", folded);
        Assert.Contains("final answer", folded);
    }

    [Fact]
    public void Layout_AllHidden_NoEmptyGroupsAndFailuresRemainDiscoverable()
    {
        var log = new TranscriptLog
        {
            VerboseCalls = false, VerboseResults = false, VerboseReview = false,
            VerboseApprovals = false, VerboseThinking = false
        };
        log.Configure(new());
        log.Add(TranscriptKind.Thinking, "private thought");
        log.Add(TranscriptKind.Tool, "private call", toolName: "read", callId: "a");
        log.Add(TranscriptKind.Approval, "", new Text("review pass"), review: true, callId: "a");
        log.Add(TranscriptKind.Result, "file content", toolName: "read", callId: "a");
        Assert.Empty(log.BuildLines(80));
        Assert.Empty(log.Targets);
        log.Add(TranscriptKind.Tool, "other call", toolName: "bash", callId: "b");
        log.Add(TranscriptKind.Error, "failure detail", callId: "b");
        Assert.Contains("Failed", TextOf(log));
        Assert.DoesNotContain("bash", TextOf(log));
        log.Toggle(Assert.Single(log.Targets));
        Assert.DoesNotContain("failure detail", TextOf(log));
        log.Toggle(log.Targets.Last());
        Assert.Contains("failure detail", TextOf(log));
        Assert.DoesNotContain("other call", TextOf(log));
        Assert.DoesNotContain("private", TextOf(log));
    }

    [Fact]
    public void Layout_CompactCommand_RespectsParentSwitchAfterReopening()
    {
        var log = new TranscriptLog { VerboseCommands = false, VerboseCalls = false };
        log.Configure(new(ToolGrouping: "each", Tools: "off"));
        log.Add(TranscriptKind.Tool, "command", toolName: "bash", callId: "a");
        log.Add(TranscriptKind.Result, "exit 0\nline1\nline2\npassed", toolName: "bash", callId: "a");
        Assert.Contains("2 output lines hidden", TextOf(log));
        log.Toggle(Assert.Single(log.Targets));
        log.VerboseResults = false;
        Assert.Empty(log.BuildLines(80));
        log.VerboseResults = true;
        Assert.DoesNotContain("passed", TextOf(log));
        log.Toggle(Assert.Single(log.Targets));
        Assert.Contains("passed", TextOf(log));
        Assert.DoesNotContain("line1", TextOf(log));
    }

    [Fact]
    public void Layout_CallWithoutVisibleResult_ExplainsWhatIsAvailable()
    {
        var log = new TranscriptLog();
        log.Configure(new(Tools: "off", ToolGrouping: "each", Process: "off"));
        log.Add(TranscriptKind.Tool, "search", toolName: "websearch", callId: "a");
        Assert.Contains("No result recorded", TextOf(log));
        log.Add(TranscriptKind.Result, "", toolName: "websearch", callId: "a");
        Assert.Contains("No output", TextOf(log));
        log.Add(TranscriptKind.Tool, "read", toolName: "read", callId: "b");
        log.Add(TranscriptKind.Result, "hidden body", toolName: "read", callId: "b");
        log.VerboseTools = false;
        Assert.Contains("Result hidden", TextOf(log));
        Assert.DoesNotContain("hidden body", TextOf(log));
        log.VerboseTools = true;
        Assert.DoesNotContain("Result hidden", TextOf(log));
        Assert.Contains("hidden body", TextOf(log));
    }

    private static string TextOf(TranscriptLog log) => string.Join("\n", log.BuildLines(80).Select(line => line.Plain));
}
