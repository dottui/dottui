// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Terminal;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:clipboard")]
public sealed class TerminalClipboardTests
{
    private const string Esc = "\x1b";

    private Func<string, string?>? _previousReader;

    // The clipboard keeps OSC 52 away from the Linux console and Apple Terminal, which the host's own TERM would select when
    // these tests run on one (TERM=linux in a bare container), so every test starts from a neutral xterm environment.
    [TestInitialize]
    public void UseNeutralTerminalEnvironment()
    {
        _previousReader = TerminalEnvironment.Reader;
        TerminalEnvironment.Reader = name => name == "TERM" ? "xterm-256color" : null;
    }

    [TestCleanup]
    public void RestoreTerminalEnvironment() => TerminalEnvironment.Reader = _previousReader ?? TerminalEnvironment.Reader;

    private static TestApplication NewApp(bool allowRead = false) =>
        new(new Label("x"), new Size(10, 3), options: new ApplicationOptions { AllowClipboardRead = allowRead });

    private static string Take(TestApplication app) => Encoding.UTF8.GetString(app.TakeOutput().Span);

    [TestMethod]
    public async Task WriteSendsOsc52AndStoresLocally()
    {
        await using var app = NewApp();
        Take(app);

        var result = await app.Application.Clipboard.WriteTextAsync("h\u00e9llo");

        Assert.AreEqual(ClipboardStatus.Success, result.Status);
        Assert.AreEqual($"{Esc}]52;c;aMOpbGxv{Esc}\\", Take(app));
        Assert.AreEqual("h\u00e9llo", (await app.Application.Clipboard.ReadTextAsync()).Text, "reads fall back to the local copy unless host reads are allowed");
    }

    [TestMethod]
    public async Task WriteOverOneMebibyteIsRejectedAndNothingIsSent()
    {
        await using var app = NewApp();
        Take(app);

        Assert.AreEqual(ClipboardStatus.Success, (await app.Application.Clipboard.WriteTextAsync(new string('a', 1_048_576))).Status);
        Take(app);
        var tooLarge = await app.Application.Clipboard.WriteTextAsync(new string('a', 1_048_577));

        Assert.AreEqual(ClipboardStatus.TooLarge, tooLarge.Status);
        Assert.AreEqual(string.Empty, Take(app));
    }

    [TestMethod]
    public async Task NoHostReadIsAttemptedUnlessAllowed()
    {
        await using var app = NewApp(allowRead: false);
        Take(app);
        var read = await app.Application.Clipboard.ReadTextAsync();
        Assert.AreEqual(ClipboardStatus.Unavailable, read.Status);
        Assert.DoesNotContain("]52;c;?", Take(app));
    }

    [TestMethod]
    public async Task AllowedReadAsksTheTerminalAndReturnsItsReply()
    {
        await using var app = NewApp(allowRead: true);
        Take(app);

        var read = app.Application.Clipboard.ReadTextAsync().AsTask();
        await app.PumpUntilIdleAsync();
        Assert.Contains($"{Esc}]52;c;?{Esc}\\", Take(app));
        app.TypeText($"{Esc}]52;c;SGVsbG8={Esc}\\");

        var result = await read.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(new ClipboardResult(ClipboardStatus.Success, "Hello"), result);
    }

    [TestMethod]
    public async Task AReadWithoutAReplyTimesOutAfterOneSecond()
    {
        await using var app = NewApp(allowRead: true);
        var read = app.Application.Clipboard.ReadTextAsync().AsTask();
        await app.PumpUntilIdleAsync();

        app.Advance(TimeSpan.FromMilliseconds(999));
        await app.PumpUntilIdleAsync();
        Assert.IsFalse(read.IsCompleted);
        app.Advance(TimeSpan.FromMilliseconds(2));

        Assert.AreEqual(ClipboardStatus.Timeout, (await read.WaitAsync(TimeSpan.FromSeconds(5))).Status);
    }

    [TestMethod]
    public async Task AnUnsolicitedClipboardReplyIsIgnored()
    {
        var input = new TextInput();
        await using var app = new TestApplication(input, new Size(10, 1), options: new ApplicationOptions { AllowClipboardRead = true });
        app.Application.SetFocus(input);
        // The marker text follows the reply on the same byte stream, so once it has arrived the reply has certainly been parsed.
        app.TypeText($"{Esc}]52;c;SGVsbG8={Esc}\\z");
        for (var i = 0; i < 500 && input.Text != "z"; i++) await Task.Delay(10);
        Assert.AreEqual("z", input.Text, "the reply was consumed without reaching the UI");

        var read = app.Application.Clipboard.ReadTextAsync().AsTask();
        await app.PumpUntilIdleAsync();
        Assert.IsFalse(read.IsCompleted, "an earlier unsolicited reply must not satisfy a later read");
        app.Advance(TimeSpan.FromSeconds(2));
        Assert.AreEqual(ClipboardStatus.Timeout, (await read.WaitAsync(TimeSpan.FromSeconds(5))).Status);
    }

    [TestMethod]
    public async Task AppleTerminalNeverReceivesOsc52()
    {
        var previous = TerminalEnvironment.Reader;
        TerminalEnvironment.Reader = name => name == "TERM_PROGRAM" ? "Apple_Terminal" : null;
        try
        {
            await using var app = NewApp(allowRead: true);
            Take(app);
            await app.Application.Clipboard.WriteTextAsync("secret");
            Assert.DoesNotContain("]52;", Take(app));
            Assert.AreEqual("secret", (await app.Application.Clipboard.ReadTextAsync()).Text);
            Assert.DoesNotContain("]52;", Take(app));
        }
        finally { TerminalEnvironment.Reader = previous; }
    }
}
