using CrystalCode.Display.Input;
using CrystalCode.Display.Input.Interfaces;
using CrystalCode.Display.Shell;

using Xunit;

namespace CrystalCode.Display.Tests.Input;

public sealed class InputDecoderTests
{
    [Theory]
    [InlineData("\u001bOR")]
    [InlineData("\u001b[R")]
    public void Push_F3SequencesOpenVisibilityWithoutConsumingCursorReports(string sequence)
    {
        var input = new InputDecoder().Push(WindowsVt(sequence));
        Assert.Equal(ConsoleKey.F3, Assert.IsType<InputKey>(Assert.Single(input)).Key);
        Assert.Empty(new InputDecoder().Push(WindowsVt("\u001b[12;34R")));
    }

    [Fact]
    public void Push_ShiftF12SelectsNextSessionPage()
    {
        var input = new InputDecoder().Push(WindowsVt("\u001b[24;2~"));
        var key = Assert.IsType<InputKey>(Assert.Single(input));
        Assert.Equal(ConsoleKey.F12, key.Key);
        Assert.Equal(ConsoleModifiers.Shift, key.Modifiers);
    }

    [Theory]
    [InlineData(ConsoleKey.F3, 13)]
    [InlineData(ConsoleKey.F9, 20)]
    [InlineData(ConsoleKey.F10, 21)]
    [InlineData(ConsoleKey.F12, 24)]
    public void Push_FunctionKeysMatchNativeAndVt(ConsoleKey key, int code)
    {
        var native = new InputDecoder().Push(Linux(new ConsoleKeyInfo('\0', key, false, false, false)));
        Assert.Equal(key, Assert.IsType<InputKey>(Assert.Single(native)).Key);
        var vt = new InputDecoder().Push(WindowsVt($"\u001b[{code}~"));
        Assert.Equal(key, Assert.IsType<InputKey>(Assert.Single(vt)).Key);
    }

    [Fact]
    public void Push_TabAndEnter_MatchOnWindowsLinuxAndMac()
    {
        var decoder = new InputDecoder();
        AssertTab(decoder.Push(Linux(new ConsoleKeyInfo('\t', ConsoleKey.Tab, false, false, false))));
        AssertTab(decoder.Push(WindowsVt("\t")));
        AssertTab(decoder.Push(Mac(new ConsoleKeyInfo('\t', ConsoleKey.Tab, false, false, false))));

        AssertEnter(decoder.Push(Linux(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false))));
        AssertEnter(decoder.Push(WindowsVt("\r")));
        AssertEnter(decoder.Push(WindowsVt("\r\n")));
        AssertEnter(decoder.Push(Mac(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false))));
    }

    [Fact]
    public void Push_UnixCtrlJ_IsNewlineNotEnter()
    {
        var events = new InputDecoder().Push(Linux(
            new ConsoleKeyInfo('\n', ConsoleKey.Enter, false, false, true)));

        var key = Assert.IsType<InputKey>(Assert.Single(events));
        Assert.Equal(ConsoleKey.J, key.Key);
        Assert.Equal('\n', key.KeyChar);
        Assert.True(key.Modifiers.HasFlag(ConsoleModifiers.Control));
    }

    [Fact]
    public void Push_UnixCtrlJBesideAnUnparsedKey_StaysANewline()
    {
        var events = new InputDecoder().Push(Linux(
            new ConsoleKeyInfo('\\', default, false, false, false),
            new ConsoleKeyInfo('\n', ConsoleKey.Enter, false, false, true)));

        Assert.Equal(2, events.Count);
        Assert.Equal('\\', Assert.IsType<InputKey>(events[0]).KeyChar);
        var newline = Assert.IsType<InputKey>(events[1]);
        Assert.Equal(ConsoleKey.J, newline.Key);
        Assert.Equal('\n', newline.KeyChar);
        Assert.NotEqual(ConsoleKey.Enter, newline.Key);
    }

    [Fact]
    public void Push_LetterY_MatchesOnEveryPlatform()
    {
        var decoder = new InputDecoder();
        AssertKey(decoder.Push(Linux(new ConsoleKeyInfo('y', ConsoleKey.Y, false, false, false))), ConsoleKey.Y, 'y');
        AssertKey(decoder.Push(WindowsVt("y")), ConsoleKey.Y, 'y');
        AssertKey(decoder.Push(Mac(new ConsoleKeyInfo('y', ConsoleKey.Y, false, false, false))), ConsoleKey.Y, 'y');
    }

    [Fact]
    public void Push_BracketedPaste_WindowsVtAndUnix()
    {
        var payload = "\u001b[200~hello\r\nworld\u001b[201~";
        var unix = UnixCsi(payload);
        var windows = WindowsVt(payload);

        AssertPaste(new InputDecoder().Push(unix), "hello\nworld");
        AssertPaste(new InputDecoder().Push(windows), "hello\nworld");
    }

    [Fact]
    public void Push_SgrWheel_WindowsVtAndUnix()
    {
        var payload = "\u001b[<64;12;8M";
        AssertWheel(new InputDecoder().Push(UnixCsi(payload)), InputWheel.LineStep);
        AssertWheel(new InputDecoder().Push(WindowsVt(payload)), InputWheel.LineStep);
    }

    [Fact]
    public void Push_X10WheelDown()
    {
        var payload = "\u001b[M" + (char)(65 + 32) + "!!";
        AssertWheel(new InputDecoder().Push(WindowsVt(payload)), -InputWheel.LineStep);
        AssertWheel(new InputDecoder().Push(UnixCsi(payload)), -InputWheel.LineStep);
    }

    [Fact]
    public void Push_SgrLeftClick_ReturnsScreenCell()
    {
        var payload = "\u001b[<0;12;8M";
        Assert.Equal(new InputClick(11, 7), Assert.Single(new InputDecoder().Push(WindowsVt(payload))));
        Assert.Equal(new InputClick(11, 7), Assert.Single(new InputDecoder().Push(UnixCsi(payload))));
    }

    [Theory]
    [InlineData("\u001b[<36;2;3M\u001b[<4;2;3m")]
    [InlineData("\u001b[<32;2;3M\u001b[<0;2;3m")]
    [InlineData("\u001b[M@\"#\u001b[M#\"#")]
    public void Push_DragAndRelease_PreservesEventOrder(string report)
    {
        IInputEvent[] expected = [new InputPointer(1, 2), new InputPointer(1, 2, Released: true)];
        Assert.Equal(expected, new InputDecoder().Push(WindowsVt(report)));
        Assert.Equal(expected, new InputDecoder().Push(UnixCsi(report)));
    }

    [Fact]
    public void Push_RawX10Clicks_DispatchesBothButtons()
    {
        var left = "\u001b[M !!";
        var right = "\u001b[M\"!!";
        Assert.Equal(new InputClick(0, 0), Assert.Single(new InputDecoder().Push(WindowsVt(left))));
        Assert.Equal(new InputClick(0, 0), Assert.Single(new InputDecoder().Push(UnixCsi(left))));
        Assert.Equal(new InputPointer(0, 0, Right: true), Assert.Single(new InputDecoder().Push(WindowsVt(right))));
        Assert.Equal(new InputPointer(0, 0, Right: true), Assert.Single(new InputDecoder().Push(UnixCsi(right))));
    }

    [Fact]
    public void Push_DotNetX10LeftAndRightClicks_AreNotComposerText()
    {
        var decoder = new InputDecoder();
        var left = DotNetX10(' ', ConsoleKey.Spacebar, '!', '!');
        var right = DotNetX10('"', default, 'A', ConsoleKey.A, 'B', ConsoleKey.B);
        if (OperatingSystem.IsWindows())
        {
            AssertKeepsF1(decoder.Push(left));
            AssertKeepsF1(decoder.Push(right));
            return;
        }

        Assert.Equal(new InputClick(0, 0), Assert.Single(decoder.Push(left)));
        Assert.Equal(new InputPointer(32, 33, Right: true), Assert.Single(decoder.Push(right)));
        Assert.Equal(new InputPointer(0, 0, Released: true), Assert.Single(decoder.Push(DotNetX10('#', '!', '!'))));

        var pressAndRelease = DotNetX10(' ', ConsoleKey.Spacebar, '!', '!');
        pressAndRelease.AddRange(DotNetX10('#', '!', '!'));
        Assert.Equal<IInputEvent>([new InputClick(0, 0), new InputPointer(0, 0, Released: true)], decoder.Push(pressAndRelease));
    }

    [Fact]
    public void Push_DotNetX10Wheel_StillScrolls()
    {
        var up = DotNetX10('`', '!', '!');
        var down = DotNetX10('a', ConsoleKey.A, '!', '!');
        if (OperatingSystem.IsWindows())
        {
            AssertKeepsF1(new InputDecoder().Push(up));
            AssertKeepsF1(new InputDecoder().Push(down));
            return;
        }

        AssertWheel(new InputDecoder().Push(up), InputWheel.LineStep);
        AssertWheel(new InputDecoder().Push(down), -InputWheel.LineStep);
    }

    [Fact]
    public void Push_F1ThatIsNotX10_StaysAKey()
    {
        var lone = new InputDecoder().Push(
            [new ConsoleKeyInfo('\0', ConsoleKey.F1, false, false, false)]);
        Assert.Equal(ConsoleKey.F1, Assert.IsType<InputKey>(Assert.Single(lone)).Key);

        var typed = new InputDecoder().Push(
        [
            new ConsoleKeyInfo('\0', ConsoleKey.F1, false, false, false),
            new ConsoleKeyInfo('A', ConsoleKey.A, true, false, false),
            new ConsoleKeyInfo('B', ConsoleKey.B, true, false, false),
            new ConsoleKeyInfo('C', ConsoleKey.C, true, false, false)
        ]);
        Assert.Equal(4, typed.Count);
        Assert.Equal(ConsoleKey.F1, Assert.IsType<InputKey>(typed[0]).Key);
        Assert.Equal('A', Assert.IsType<InputKey>(typed[1]).KeyChar);
    }

    [Fact]
    public void Push_OrphanX10Click_IsNotComposerText()
    {
        Assert.Empty(new InputDecoder().Push(WindowsVt("[M !!")));
        Assert.Empty(new InputDecoder().Push(WindowsVt("[M\"!!")));
        AssertPaste(new InputDecoder().Push(WindowsVt("[More]")), "[More]");
    }

    [Fact]
    public void Push_RepeatedArrowsRemainKeysOnEveryPlatform()
    {
        var payload = "\u001b[A\u001b[A\u001b[A";
        AssertArrows(new InputDecoder().Push(WindowsVt(payload)), 3);
        AssertArrows(new InputDecoder().Push(UnixCsi(payload)), 3);

        var linux = Linux(
            new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false),
            new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));
        AssertArrows(new InputDecoder().Push(linux), 2);
    }

    [Fact]
    public void Push_WheelAndParsedArrowsRemainDistinctInOneBurst()
    {
        var burst = UnixCsi("\u001b[<64;12;8M");
        burst.Add(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));

        var events = new InputDecoder().Push(burst);

        Assert.Collection(events,
            item => Assert.Equal(InputWheel.LineStep, Assert.IsType<InputWheel>(item).Delta),
            item => Assert.Equal(ConsoleKey.UpArrow, Assert.IsType<InputKey>(item).Key));
    }

    [Fact]
    public void Push_SeparateWheelReportsNeverBecomeHistoryKeys()
    {
        var decoder = new InputDecoder();

        AssertWheel(decoder.Push(WindowsVt("\u001b[<64;12;8M")), InputWheel.LineStep);
        AssertWheel(decoder.Push(WindowsVt("\u001b[<65;12;8M")), -InputWheel.LineStep);
    }

    [Fact]
    public void Push_HorizontalWheelAndSgrReleaseAreIgnored()
    {
        var decoder = new InputDecoder();

        Assert.Empty(decoder.Push(WindowsVt("\u001b[<66;12;8M")));
        Assert.Empty(decoder.Push(WindowsVt("\u001b[<64;12;8m")));
    }

    [Fact]
    public void Push_SingleCsiUp_IsArrowKey()
    {
        var events = new InputDecoder().Push(WindowsVt("\u001b[A"));
        var key = Assert.IsType<InputKey>(Assert.Single(events));
        Assert.Equal(ConsoleKey.UpArrow, key.Key);
        Assert.False(ScrollInput.TryKeyScroll(key, scrollPlainArrows: false, 8, out _));
        Assert.True(ScrollInput.TryKeyScroll(key, scrollPlainArrows: true, 8, out var delta));
        Assert.Equal(InputWheel.LineStep, delta);
    }

    [Fact]
    public void Push_KittyAndCsiTabEnterBackspace()
    {
        AssertKey(new InputDecoder().Push(WindowsVt("\u001b[9u")), ConsoleKey.Tab, '\t');
        var backTab = Assert.IsType<InputKey>(Assert.Single(new InputDecoder().Push(WindowsVt("\u001b[Z"))));
        Assert.Equal(new InputKey(ConsoleKey.Tab, '\t', ConsoleModifiers.Shift), backTab);
        AssertKey(new InputDecoder().Push(WindowsVt("\u001b[13u")), ConsoleKey.Enter, '\r');
        AssertKey(new InputDecoder().Push(WindowsVt("\u001b[127u")), ConsoleKey.Backspace, '\b');
        AssertKey(new InputDecoder().Push(UnixCsi("\u001b[127u")), ConsoleKey.Backspace, '\b');
        var shiftTab = Assert.IsType<InputKey>(Assert.Single(new InputDecoder().Push(WindowsVt("\u001b[9;2u"))));
        Assert.Equal(ConsoleKey.Tab, shiftTab.Key);
        Assert.True(shiftTab.Modifiers.HasFlag(ConsoleModifiers.Shift));
    }

    [Fact]
    public void Push_MacOptionB_IsAltB()
    {
        var option = new List<ConsoleKeyInfo>
        {
            new('\u001b', ConsoleKey.Escape, false, false, false),
            new('b', ConsoleKey.B, false, false, false)
        };
        var windowsOption = WindowsVt("\u001bb");
        AssertAltB(new InputDecoder().Push(option));
        AssertAltB(new InputDecoder().Push(windowsOption));

        var nativeAlt = Mac(new ConsoleKeyInfo('b', ConsoleKey.B, false, true, false));
        AssertAltB(new InputDecoder().Push(nativeAlt));
    }

    [Fact]
    public void Push_MacOptionBackspace_IsAltBackspace()
    {
        var option = new List<ConsoleKeyInfo>
        {
            new('\u001b', ConsoleKey.Escape, false, false, false),
            new('\u007f', ConsoleKey.None, false, false, false)
        };
        var key = Assert.IsType<InputKey>(Assert.Single(new InputDecoder().Push(option)));
        Assert.Equal(ConsoleKey.Backspace, key.Key);
        Assert.True(key.Modifiers.HasFlag(ConsoleModifiers.Alt));
    }

    [Fact]
    public void Push_CtrlW_FromControlChar()
    {
        var events = new InputDecoder().Push(WindowsVt("\u0017"));
        var key = Assert.IsType<InputKey>(Assert.Single(events));
        Assert.Equal(ConsoleKey.W, key.Key);
        Assert.True(key.Modifiers.HasFlag(ConsoleModifiers.Control));
    }

    [Fact]
    public void Push_CtrlUpCsi_HasControlModifier()
    {
        var events = new InputDecoder().Push(WindowsVt("\u001b[1;5A"));
        var key = Assert.IsType<InputKey>(Assert.Single(events));
        Assert.Equal(ConsoleKey.UpArrow, key.Key);
        Assert.True(key.Modifiers.HasFlag(ConsoleModifiers.Control));
    }

    [Fact]
    public void Push_HeuristicPaste_DoesNotSubmitOnCrlf()
    {
        var events = new InputDecoder().Push(WindowsVt("ab\r\ncd"));
        var paste = Assert.IsType<InputPaste>(Assert.Single(events));
        Assert.Equal("ab\ncd", paste.Text);
    }

    [Fact]
    public void Push_TrailingEnter_StaysAKey()
    {
        var events = new InputDecoder().Push(WindowsVt("thanks\r"));

        Assert.Equal(7, events.Count);
        Assert.Equal(ConsoleKey.Enter, Assert.IsType<InputKey>(events[^1]).Key);
    }

    [Fact]
    public void Push_ShortPrintableBurst_StaysPaste()
    {
        AssertPaste(new InputDecoder().Push(WindowsVt("ab")), "ab");
    }

    [Fact]
    public void Push_OrphanMouseAndModeReports_AreNotComposerText()
    {
        Assert.Empty(new InputDecoder().Push(WindowsVt("[<64;12;8M")));
        Assert.Empty(new InputDecoder().Push(WindowsVt("[?2004h[?1000h")));
        Assert.Empty(new InputDecoder().Push(WindowsVt("[24;8R")));
        AssertPaste(new InputDecoder().Push(WindowsVt("[<64;12")), "[<64;12");
        AssertPaste(new InputDecoder().Push(WindowsVt("[12;40")), "[12;40");
        AssertPaste(new InputDecoder().Push(WindowsVt("[link](url)")), "[link](url)");
    }

    [Fact]
    public void Push_BackspaceInBurst_StaysKeys()
    {
        var burst = Linux(
            new ConsoleKeyInfo('a', ConsoleKey.A, false, false, false),
            new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false),
            new ConsoleKeyInfo('b', ConsoleKey.B, false, false, false));
        var events = new InputDecoder().Push(burst);

        Assert.Equal(3, events.Count);
        Assert.Equal(ConsoleKey.Backspace, Assert.IsType<InputKey>(events[1]).Key);
    }

    [Fact]
    public void Push_HeuristicPaste_StripsControlsAndKeepsText()
    {
        var burst = Linux(
            new ConsoleKeyInfo('a', ConsoleKey.A, false, false, false),
            new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false),
            new ConsoleKeyInfo('b', ConsoleKey.B, false, false, false),
            new ConsoleKeyInfo('\u0001', ConsoleKey.A, false, false, true));
        AssertPaste(new InputDecoder().Push(burst), "a\nb");
    }

    [Fact]
    public void Push_BracketedPaste_DropsInvisibleAndBidiControls()
    {
        var unix = UnixCsi("\u001b[200~a\u2063b\u202ec\u200bd\u0085e\u001b[201~");

        AssertPaste(new InputDecoder().Push(unix), "abcde");
    }

    [Fact]
    public void Push_CtrlVInBurst_PreservesKeyOrder()
    {
        var ctrlV = new ConsoleKeyInfo('\u0016', ConsoleKey.V, false, false, true);
        var letter = new ConsoleKeyInfo('x', ConsoleKey.X, false, false, false);
        var enter = new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false);

        var events = new InputDecoder().Push(Linux(ctrlV, letter, enter));

        Assert.Collection(events,
            item => Assert.Equal(ConsoleKey.V, Assert.IsType<InputKey>(item).Key),
            item => Assert.Equal(ConsoleKey.X, Assert.IsType<InputKey>(item).Key),
            item => Assert.Equal(ConsoleKey.Enter, Assert.IsType<InputKey>(item).Key));
    }

    [Fact]
    public void Push_VtCtrlVInBurst_PreservesKeyOrder()
    {
        var events = new InputDecoder().Push(WindowsVt("x\u0016\r"));

        Assert.Collection(events,
            item => Assert.Equal(ConsoleKey.X, Assert.IsType<InputKey>(item).Key),
            item => Assert.Equal(ConsoleKey.V, Assert.IsType<InputKey>(item).Key),
            item => Assert.Equal(ConsoleKey.Enter, Assert.IsType<InputKey>(item).Key));
    }

    [Fact]
    public void Push_WindowsControlCharacterWithoutMetadata_RecognizesCtrlV()
    {
        var key = Assert.IsType<InputKey>(
            Assert.Single(new InputDecoder().Push(
                [new ConsoleKeyInfo('\u0016', ConsoleKey.None, false, false, false)])));

        Assert.Equal(ConsoleKey.V, key.Key);
        Assert.True(key.Modifiers.HasFlag(ConsoleModifiers.Control));
    }

    [Fact]
    public void Push_HoldsPasteUntilEndMarker()
    {
        var windows = new InputDecoder();
        Assert.Empty(windows.Push(WindowsVt("\u001b[200~hel")));
        Assert.True(windows.IsPasteOpen);
        AssertPaste(windows.Push(WindowsVt("lo\u001b[201~")), "hello");
        Assert.False(windows.IsPasteOpen);

        var unix = new InputDecoder();
        Assert.Empty(unix.Push(UnixCsi("\u001b[200~hel")));
        AssertPaste(unix.Push(UnixCsi("lo\u001b[201~")), "hello");
    }

    [Fact]
    public void Push_ResetClearsOpenPaste()
    {
        var decoder = new InputDecoder();
        _ = decoder.Push(WindowsVt("\u001b[200~held"));
        decoder.Reset();
        Assert.False(decoder.IsPasteOpen);
        AssertKey(decoder.Push(WindowsVt("y")), ConsoleKey.Y, 'y');
    }

    [Fact]
    public void Push_IncompleteCsi_HeldAcrossBursts()
    {
        var decoder = new InputDecoder();
        Assert.Empty(decoder.Push(WindowsVt("\u001b[")));
        AssertKey(decoder.Push(WindowsVt("A")), ConsoleKey.UpArrow, '\0');
    }

    private static void AssertKeepsF1(IReadOnlyList<IInputEvent> events)
    {
        Assert.Equal(4, events.Count);
        Assert.Equal(ConsoleKey.F1, Assert.IsType<InputKey>(events[0]).Key);
        Assert.DoesNotContain(events, static item => item is InputWheel);
    }

    private static void AssertAltB(IReadOnlyList<IInputEvent> events)
    {
        var key = Assert.IsType<InputKey>(Assert.Single(events));
        Assert.Equal(ConsoleKey.B, key.Key);
        Assert.True(key.Modifiers.HasFlag(ConsoleModifiers.Alt));
    }

    private static void AssertTab(IReadOnlyList<IInputEvent> events)
    {
        var key = Assert.IsType<InputKey>(Assert.Single(events));
        Assert.Equal(ConsoleKey.Tab, key.Key);
    }

    private static void AssertEnter(IReadOnlyList<IInputEvent> events)
    {
        var key = Assert.IsType<InputKey>(Assert.Single(events));
        Assert.Equal(ConsoleKey.Enter, key.Key);
    }

    private static void AssertKey(IReadOnlyList<IInputEvent> events, ConsoleKey expected, char keyChar)
    {
        var key = Assert.IsType<InputKey>(Assert.Single(events));
        Assert.Equal(expected, key.Key);
        Assert.Equal(keyChar, key.KeyChar);
    }

    private static void AssertPaste(IReadOnlyList<IInputEvent> events, string text)
    {
        var paste = Assert.IsType<InputPaste>(Assert.Single(events));
        Assert.Equal(text, paste.Text);
    }

    private static void AssertWheel(IReadOnlyList<IInputEvent> events, int delta)
    {
        var wheel = Assert.IsType<InputWheel>(Assert.Single(events));
        Assert.Equal(delta, wheel.Delta);
    }

    private static void AssertArrows(IReadOnlyList<IInputEvent> events, int count)
    {
        Assert.Equal(count, events.Count);
        foreach (var item in events)
        {
            Assert.Equal(ConsoleKey.UpArrow, Assert.IsType<InputKey>(item).Key);
        }
    }

    private static List<ConsoleKeyInfo> DotNetX10(char button, char x, char y) =>
        DotNetX10(button, default, x, default, y, default);

    private static List<ConsoleKeyInfo> DotNetX10(
        char button,
        ConsoleKey buttonKey,
        char x,
        char y) =>
        DotNetX10(button, buttonKey, x, default, y, default);

    private static List<ConsoleKeyInfo> DotNetX10(
        char button,
        ConsoleKey buttonKey,
        char x,
        ConsoleKey xKey,
        char y,
        ConsoleKey yKey) =>
    [
        new('\0', ConsoleKey.F1, false, false, false),
        new(button, buttonKey, false, false, false),
        new(x, xKey, x is >= 'A' and <= 'Z', false, false),
        new(y, yKey, y is >= 'A' and <= 'Z', false, false)
    ];

    private static List<ConsoleKeyInfo> Linux(params ConsoleKeyInfo[] keys) => [.. keys];

    private static List<ConsoleKeyInfo> Mac(params ConsoleKeyInfo[] keys) => [.. keys];

    private static List<ConsoleKeyInfo> WindowsVt(string text)
    {
        var burst = new List<ConsoleKeyInfo>();
        foreach (var ch in text)
        {
            burst.Add(new ConsoleKeyInfo(ch, default, false, false, false));
        }

        return burst;
    }

    private static List<ConsoleKeyInfo> UnixCsi(string text)
    {
        var burst = new List<ConsoleKeyInfo>();
        foreach (var ch in text)
        {
            var key = ch == '\u001b' ? ConsoleKey.Escape : ConsoleKey.None;
            burst.Add(new ConsoleKeyInfo(ch, key, false, false, false));
        }

        return burst;
    }
}
