// SPDX-License-Identifier: MIT

using System.Text;
using System.Text.Json;
using DotTui.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui.Terminal;
using DotTui.Widgets;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:asciinema-recording")]
public sealed class RecordingTransportTests
{
    private static readonly RecordingOptions Env = new() { Env = new Dictionary<string, string> { ["TERM"] = "xterm-256color" } };

    private static string Lines(MemoryStream stream) => Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n");

    [TestMethod]
    public async Task AScriptedSessionProducesTheExactAsciicastV2Stream()
    {
        var clock = new ManualTimeProvider();
        var terminal = new TestTerminal(new Size(80, 24), new TerminalCapabilities());
        var output = new MemoryStream();
        var recording = new RecordingTransport(terminal, output, Env with { TimeProvider = clock });

        await recording.EnterAsync(TerminalMode.Raw);
        await recording.WriteAsync(Encoding.UTF8.GetBytes("hello\u001b[1m"));
        clock.Advance(TimeSpan.FromSeconds(1.5));
        await recording.WriteAsync(Encoding.UTF8.GetBytes("w\u00f6rld\r\n"));
        terminal.Resize(new Size(100, 30));
        clock.Advance(TimeSpan.FromSeconds(0.25));
        Assert.AreEqual(new TerminalSize(100, 30), recording.GetSize());
        Assert.AreEqual(new TerminalSize(100, 30), recording.GetSize());
        clock.Advance(TimeSpan.FromSeconds(0.25));
        var euro = Encoding.UTF8.GetBytes("\u20ac");
        await recording.WriteAsync(euro.AsMemory(0, 1));
        clock.Advance(TimeSpan.FromSeconds(0.5));
        await recording.WriteAsync(euro.AsMemory(1).ToArray().Concat("x"u8.ToArray()).ToArray());

        const string expected = """
            {"version":2,"width":80,"height":24,"timestamp":946684800,"env":{"TERM":"xterm-256color"}}
            [0.000000,"o","hello\u001B[1m"]
            [1.500000,"o","wörld\r\n"]
            [1.750000,"r","100x30"]
            [2.500000,"o","€x"]

            """;
        Assert.AreEqual(expected.ReplaceLineEndings("\n"), Lines(output));
    }

    [TestMethod]
    public async Task InputIsRecordedOnlyWhenAskedFor()
    {
        foreach (var recordInput in new[] { false, true })
        {
            var clock = new ManualTimeProvider();
            var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
            var output = new MemoryStream();
            var recording = new RecordingTransport(terminal, output, Env with { TimeProvider = clock, RecordInput = recordInput });
            await recording.EnterAsync(TerminalMode.Raw);
            terminal.FeedUtf8("q"u8);
            clock.Advance(TimeSpan.FromSeconds(2));

            var buffer = new byte[8];
            Assert.AreEqual(1, await recording.ReadAsync(buffer));

            var lines = Lines(output).TrimEnd('\n').Split('\n');
            if (recordInput) CollectionAssert.AreEqual(new[] { lines[0], "[2.000000,\"i\",\"q\"]" }, lines);
            else Assert.HasCount(1, lines);
        }
    }

    [TestMethod]
    public async Task AFailedWriteIsNotRecordedAndDisposeLeavesTheOutputOpen()
    {
        var terminal = new TestTerminal(new Size(10, 5), new TerminalCapabilities());
        var output = new MemoryStream();
        var recording = new RecordingTransport(terminal, output, Env);
        await recording.EnterAsync(TerminalMode.Raw);
        terminal.FailNextWrite(new IOException("boom"));

        await Assert.ThrowsExactlyAsync<IOException>(async () => await recording.WriteAsync("lost"u8.ToArray()));
        await recording.WriteAsync("kept"u8.ToArray());
        await recording.DisposeAsync();
        await recording.WriteAsync("after"u8.ToArray());

        var text = Lines(output);
        Assert.DoesNotContain("lost", text);
        StringAssert.Contains(text, "\"kept\"");
        Assert.DoesNotContain("after", text);
        Assert.IsTrue(output.CanWrite, "the output stream belongs to the caller");
    }

    [TestMethod]
    public async Task ARealSessionIsRecordedFromItsHeaderThroughItsFirstFrame()
    {
        var terminal = new TestTerminal(new Size(20, 4), new TerminalCapabilities());
        var output = new MemoryStream();
        var recording = new RecordingTransport(terminal, output, Env);
        await using (var session = await TerminalSession.OpenAsync(recording, new TerminalOptions()))
        {
            session.Draw(frame => frame.Render(new Text("recorded"), new Rect(0, 0, 20, 1)));
        }

        var lines = Lines(output).TrimEnd('\n').Split('\n');
        using var header = JsonDocument.Parse(lines[0]);
        Assert.AreEqual(2, header.RootElement.GetProperty("version").GetInt32());
        Assert.AreEqual(20, header.RootElement.GetProperty("width").GetInt32());
        Assert.AreEqual(4, header.RootElement.GetProperty("height").GetInt32());
        var events = lines.Skip(1).Select(line => JsonDocument.Parse(line).RootElement).ToList();
        Assert.IsTrue(events.All(e => e.GetArrayLength() == 3 && e[1].GetString() == "o"));
        var recorded = string.Concat(events.Select(e => e[2].GetString()));
        StringAssert.Contains(recorded, "\u001b[?1049h");
        StringAssert.Contains(recorded, "recorded");
        Assert.IsLessThan(recorded.IndexOf("recorded", StringComparison.Ordinal), recorded.IndexOf("\u001b[?1049h", StringComparison.Ordinal));
        Assert.IsGreaterThan(recorded.IndexOf("recorded", StringComparison.Ordinal), recorded.LastIndexOf("\u001b[?1049l", StringComparison.Ordinal));
    }
}
