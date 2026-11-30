// SPDX-License-Identifier: MIT

using System.Text;

namespace DotTui.Terminal.Pty;

/// <summary>Builds the two strings <c>CreateProcessW</c> takes instead of an argv array and an environment map. Pure text, so it is testable on every OS.</summary>
internal static class WindowsCommandLine
{
    /// <summary>Joins <paramref name="fileName"/> and <paramref name="arguments"/> into a command line that <c>CommandLineToArgvW</c> and the C runtime split back into exactly those arguments (backslashes are literal unless they precede a double quote).</summary>
    internal static string Build(string fileName, IReadOnlyList<string> arguments)
    {
        var sb = new StringBuilder();
        // The program name is parsed separately by CreateProcess: a leading quote runs to the next quote, with no escapes.
        sb.Append('"').Append(fileName).Append('"');
        foreach (var argument in arguments)
        {
            sb.Append(' ');
            AppendArgument(sb, argument);
        }
        return sb.ToString();
    }

    private static void AppendArgument(StringBuilder sb, string argument)
    {
        if (argument.Length > 0 && argument.AsSpan().IndexOfAny(" \t\n\v\"") < 0)
        {
            sb.Append(argument);
            return;
        }
        sb.Append('"');
        for (var i = 0; ; i++)
        {
            var backslashes = 0;
            while (i < argument.Length && argument[i] == '\\')
            {
                i++;
                backslashes++;
            }
            if (i == argument.Length)
            {
                // Backslashes before the closing quote must be doubled so they do not escape it.
                sb.Append('\\', backslashes * 2);
                break;
            }
            if (argument[i] == '"')
            {
                sb.Append('\\', backslashes * 2 + 1).Append('"');
            }
            else
            {
                sb.Append('\\', backslashes).Append(argument[i]);
            }
        }
        sb.Append('"');
    }

    /// <summary>Formats an environment as the <c>NAME=value\0NAME=value\0\0</c> UTF-16 block <c>CreateProcessW</c> expects with <c>CREATE_UNICODE_ENVIRONMENT</c>, sorted by name case-insensitively as Windows requires.</summary>
    internal static string BuildEnvironmentBlock(IEnumerable<KeyValuePair<string, string>> environment)
    {
        var sorted = environment.ToList();
        sorted.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Key, b.Key));
        var sb = new StringBuilder();
        foreach (var (name, value) in sorted) sb.Append(name).Append('=').Append(value).Append('\0');
        // An empty environment still needs its terminating pair of NULs.
        if (sorted.Count == 0) sb.Append('\0');
        return sb.Append('\0').ToString();
    }
}
