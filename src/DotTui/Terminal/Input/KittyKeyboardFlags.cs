// SPDX-License-Identifier: MIT

namespace DotTui;

/// <summary>The progressive-enhancement flags of the Kitty keyboard protocol a session asks the terminal for
/// (<c>CSI &gt; flags u</c>). The values are the protocol's bit values, so <c>(int)flags</c> is exactly what is written.</summary>
[Flags]
public enum KittyKeyboardFlags
{
    /// <summary>No enhancement: the session does not push any flags.</summary>
    None = 0,
    /// <summary>Flag 1: report keys that have no unambiguous legacy encoding (Shift+Enter, Ctrl+I versus Tab, Escape) as <c>CSI u</c>.</summary>
    DisambiguateEscapeCodes = 1,
    /// <summary>Flag 2: report repeat and release events, delivered as <see cref="KeyEvent.Action"/>.</summary>
    ReportEventTypes = 2,
    /// <summary>Flag 4: report the shifted and base-layout keys, delivered as <see cref="KeyEvent.KittyAlternateKey"/> and <see cref="KeyEvent.KittyBaseKey"/>.</summary>
    ReportAlternateKeys = 4,
    /// <summary>Flag 8: report every key, including plain text and Enter, Tab and Backspace, as <c>CSI u</c>.</summary>
    ReportAllKeysAsEscapeCodes = 8,
    /// <summary>Flag 16: report the text a key produces alongside its escape code, delivered as <see cref="KeyEvent.Text"/>. The protocol defines it only together with <see cref="ReportAllKeysAsEscapeCodes"/>.</summary>
    ReportAssociatedText = 16,
}
