// SPDX-License-Identifier: MIT

using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Terminal.Emulation;
using DotTui.Testing;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:security-redaction")]
public sealed class SecurityRedactionTests
{
    [TestMethod]
    public async Task PasswordTextInputContentNeverReachesTheSemanticSnapshot()
    {
        var password = new TextInput { Password = true, Id = "pw" };
        await using var app = new TestApplication(new Column([password]), new Size(20, 3));
        app.SendKey(new KeyEvent(Key.Tab));
        await app.PumpUntilIdleAsync();
        app.TypeText("hunter2");
        await app.PumpUntilIdleAsync();

        Assert.AreEqual("hunter2", password.Text, "the control's own model legitimately holds the real value.");

        var semantics = app.CaptureSemantics();
        var node = semantics.Children[0].Children.Single(c => c.Name == "pw");
        Assert.AreNotEqual("hunter2", node.Value);
        Assert.DoesNotContain("hunter2", node.Value ?? string.Empty);
        Assert.AreEqual("\u2022\u2022\u2022\u2022", node.Value);
    }

    [TestMethod]
    public void PasswordCellsInTheRenderedFrameShowMaskGlyphsNeverTheRawCharacters()
    {
        var password = new TextInput { Password = true, Text = "hunter2" };
        var buffer = new CellBuffer(new Size(20, 1));
        password.Arrange(new Rect(0, 0, 20, 1));
        var app = new Application();
        password.AttachForTesting(app);
        var frame = new Frame(buffer, new Rect(0, 0, 20, 1), null);
        password.Render(frame);

        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < 7; i++) sb.Append(buffer[i, 0].Glyph);
        var rendered = sb.ToString();
        Assert.AreEqual("*******", rendered);
        Assert.DoesNotContain("hunter2", rendered);
        password.DetachForTesting();
    }

    [TestMethod]
    public void MalformedHyperlinkWithNoSeparatorReportsAnEmptyTargetNeverGarbageOrACrash()
    {
        var screen = new TerminalScreen(new Size(10, 2));
        var reported = new List<string>();
        screen.HyperlinkRequested += url => reported.Add(url);

        // OSC 8 without a ';' separator between params and URI is malformed per the real spec.
        screen.Feed(Encoding.UTF8.GetBytes("\x1b]8;not-a-valid-payload\x07"));

        Assert.HasCount(1, reported);
        Assert.AreEqual(string.Empty, reported[0]);
    }

    [TestMethod]
    public void ControlBytesEmbeddedInAnOscPayloadDoNotTerminateEarlyOrCorruptSubsequentParsing()
    {
        var screen = new TerminalScreen(new Size(10, 2));
        // A lone ESC inside the OSC body (not forming a real ST) must not end the sequence early; the
        // real terminator (BEL) still ends it, and parsing afterward is unaffected.
        var bytes = new List<byte>();
        bytes.AddRange("\x1b]2;evil"u8.ToArray());
        bytes.Add(0x1b); // lone ESC, not followed by '\' - not a valid ST
        bytes.AddRange("X\x07"u8.ToArray());
        bytes.AddRange(Encoding.UTF8.GetBytes("safe"));
        screen.Feed(bytes.ToArray());

        Assert.IsNotNull(screen); // must not throw
        Assert.AreEqual("s", screen.Capture()[0].Glyph, "parsing must resynchronize and print the text that followed the OSC sequence.");
    }
}
