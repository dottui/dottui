// SPDX-License-Identifier: MIT

namespace DotTui.Terminal;

/// <summary>Reads terminal-identifying environment variables. The result is only a hint: a negotiated
/// XTVERSION reply always overrides it.</summary>
internal static class TerminalEnvironment
{
    /// <summary>The variable reader; replaced by tests so they never touch the process environment.</summary>
    internal static Func<string, string?> Reader { get; set; } = Environment.GetEnvironmentVariable;

    /// <summary>Returns a variable's value, treating an empty string as unset.</summary>
    internal static string? Get(string name) { var value = Reader(name); return string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>Guesses the terminal from environment variables.</summary>
    internal static TerminalKind DetectKind()
    {
        if (Get("KITTY_WINDOW_ID") is not null) return TerminalKind.Kitty;
        if (Get("WT_SESSION") is not null) return TerminalKind.WindowsTerminal;
        if (string.Equals(Get("ConEmuANSI"), "ON", StringComparison.OrdinalIgnoreCase)) return TerminalKind.ConEmu;
        switch (Get("TERM_PROGRAM"))
        {
            case "iTerm.app": return TerminalKind.ITerm2;
            case "WezTerm": return TerminalKind.WezTerm;
            case "ghostty": return TerminalKind.Ghostty;
            case "vscode": return TerminalKind.VsCode;
            case "Apple_Terminal": return TerminalKind.AppleTerminal;
            case "tmux": return TerminalKind.Tmux;
        }
        var term = Get("TERM");
        if (term is null) return TerminalKind.Unknown;
        if (term == "xterm-kitty") return TerminalKind.Kitty;
        if (term.StartsWith("foot", StringComparison.Ordinal)) return TerminalKind.Foot;
        if (term == "alacritty") return TerminalKind.Alacritty;
        if (term == "linux") return TerminalKind.LinuxConsole;
        return TerminalKind.Unknown;
    }
}
