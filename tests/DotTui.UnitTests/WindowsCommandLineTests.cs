// SPDX-License-Identifier: MIT

using System.Text;
using DotTui.Terminal.Pty;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
public sealed class WindowsCommandLineTests
{
    /// <summary>An independent reader of the Microsoft C runtime argv rules, so the builder is checked against the parser that will receive its output rather than against its own algorithm.</summary>
    private static List<string> ParseArguments(string commandLine)
    {
        var result = new List<string>();
        var i = 0;
        // The program name: quoted to the next quote, or up to whitespace.
        if (commandLine[0] == '"')
        {
            var end = commandLine.IndexOf('"', 1);
            result.Add(commandLine[1..end]);
            i = end + 1;
        }
        while (i < commandLine.Length)
        {
            while (i < commandLine.Length && commandLine[i] is ' ' or '\t') i++;
            if (i >= commandLine.Length) break;
            var arg = new StringBuilder();
            var inQuotes = false;
            while (i < commandLine.Length && (inQuotes || commandLine[i] is not (' ' or '\t')))
            {
                var backslashes = 0;
                while (i < commandLine.Length && commandLine[i] == '\\') { backslashes++; i++; }
                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    arg.Append('\\', backslashes / 2);
                    if (backslashes % 2 == 1) arg.Append('"');
                    else inQuotes = !inQuotes;
                    i++;
                }
                else
                {
                    arg.Append('\\', backslashes);
                    if (i < commandLine.Length && (inQuotes || commandLine[i] is not (' ' or '\t'))) { arg.Append(commandLine[i]); i++; }
                }
            }
            result.Add(arg.ToString());
        }
        return result;
    }

    [TestMethod]
    [TestCategory("acceptance:pty-process")]
    public void ArgumentsSurviveTheRoundTripThroughTheRuntimeArgvRules()
    {
        string[] arguments =
        [
            "plain", "two words", "", "say \"hi\"", @"C:\dir\", @"C:\my dir\", @"\\server\share", "a\\\"b", "tab\there", "trailing\\\\", "\"", "\\\"",
        ];

        var commandLine = WindowsCommandLine.Build(@"C:\Program Files\tool.exe", arguments);

        CollectionAssert.AreEqual(new[] { @"C:\Program Files\tool.exe" }.Concat(arguments).ToArray(), ParseArguments(commandLine), $"{commandLine} => [{string.Join("|", ParseArguments(commandLine))}]");
    }

    [TestMethod]
    [TestCategory("acceptance:pty-process")]
    public void ArgumentsThatNeedNoQuotingAreLeftAlone()
    {
        Assert.AreEqual("\"cmd\" /c echo hi", WindowsCommandLine.Build("cmd", ["/c", "echo", "hi"]));
        Assert.AreEqual(@"""cmd"" C:\dir\", WindowsCommandLine.Build("cmd", [@"C:\dir\"]));
    }

    [TestMethod]
    [TestCategory("acceptance:pty-process")]
    public void EnvironmentBlockIsSortedIgnoringCaseAndDoubleNulTerminated()
    {
        var block = WindowsCommandLine.BuildEnvironmentBlock(
        [
            new KeyValuePair<string, string>("path", "C:\\bin"),
            new KeyValuePair<string, string>("Alpha", "1"),
            new KeyValuePair<string, string>("TERM", "xterm-256color"),
        ]);

        Assert.AreEqual("Alpha=1\0path=C:\\bin\0TERM=xterm-256color\0\0", block);
        Assert.AreEqual("\0\0", WindowsCommandLine.BuildEnvironmentBlock([]));
    }

    [TestMethod]
    [TestCategory("acceptance:pty-process")]
    public void ChildEnvironmentDefaultsTermAndAppliesOverridesAndRemovals()
    {
        var parent = new Dictionary<string, string> { ["TERM"] = "dumb", ["HOME"] = "/home/x", ["KEEP"] = "1" };
        var info = new PtyStartInfo("tool", [], new Size(80, 24))
        {
            Environment = new Dictionary<string, string?> { ["HOME"] = null, ["EXTRA"] = "e" },
        };

        var env = info.BuildEnvironment(parent).ToDictionary(p => p.Key, p => p.Value);

        Assert.AreEqual("xterm-256color", env["TERM"], "the parent's TERM describes the parent's terminal, not the pseudo-terminal");
        Assert.IsFalse(env.ContainsKey("HOME"));
        Assert.AreEqual("1", env["KEEP"]);
        Assert.AreEqual("e", env["EXTRA"]);

        var custom = info with { Environment = new Dictionary<string, string?> { ["TERM"] = "vt100" } };
        Assert.AreEqual("vt100", custom.BuildEnvironment(parent).Single(p => p.Key == "TERM").Value);
    }
}
