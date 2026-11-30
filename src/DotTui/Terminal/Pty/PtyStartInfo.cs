// SPDX-License-Identifier: MIT

namespace DotTui.Terminal.Pty;

/// <summary>Describes a child process to run attached to a new pseudo-terminal (a Unix PTY or a Windows ConPTY).</summary>
/// <param name="FileName">The executable to run. A bare name is resolved against the parent's <c>PATH</c>.</param>
/// <param name="Arguments">The arguments after the program name; the program name itself is never part of this list.</param>
/// <param name="Size">The initial terminal size in columns and rows.</param>
public sealed record PtyStartInfo(string FileName, IReadOnlyList<string> Arguments, Size Size)
{
    /// <summary>The child's working directory, or null to inherit the parent's.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>Environment overrides applied on top of the parent's environment. A null value removes the variable. <c>TERM</c> defaults to <c>xterm-256color</c> because the parent's <c>TERM</c> describes the parent's terminal, not the pseudo-terminal; set it here to override.</summary>
    public IReadOnlyDictionary<string, string?>? Environment { get; init; }

    /// <summary>Builds the child's environment: the parent's variables, <c>TERM=xterm-256color</c>, then <see cref="Environment"/> overrides (null values remove). Ordered by name so the result is deterministic.</summary>
    internal List<KeyValuePair<string, string>> BuildEnvironment(IDictionary<string, string> parent)
    {
        var merged = new Dictionary<string, string>(parent, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        {
            ["TERM"] = "xterm-256color",
        };
        if (Environment is not null)
            foreach (var (name, value) in Environment)
            {
                if (value is null) merged.Remove(name);
                else merged[name] = value;
            }
        var result = new List<KeyValuePair<string, string>>(merged);
        result.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));
        return result;
    }

    /// <summary>Snapshots the current process environment as a name-to-value map.</summary>
    internal static Dictionary<string, string> CurrentEnvironment()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
            if (entry.Key is string key && entry.Value is string value) map[key] = value;
        return map;
    }

    /// <summary>Validates the fields every backend relies on.</summary>
    internal void Validate()
    {
        if (string.IsNullOrEmpty(FileName)) throw new ArgumentException("FileName must not be empty.", nameof(FileName));
        ArgumentNullException.ThrowIfNull(Arguments);
        if (Size.Width <= 0 || Size.Height <= 0) throw new ArgumentException("Size must be at least 1x1.", nameof(Size));
        if (Size.Width > ushort.MaxValue || Size.Height > ushort.MaxValue) throw new ArgumentException("Size is too large.", nameof(Size));
    }
}
