// SPDX-License-Identifier: MIT

using System.Text.Json;

namespace DotTui.TestInfrastructure;

/// <summary>Envelope kinds for the pty-launcher wire protocol:
/// one byte kind + little-endian uint32 payload length (max 16 MiB) + payload.</summary>
public enum PtyEventKind : byte
{
    Output = 16,
    Started = 17,
    ChildExit = 18,
    ModeSnapshot = 19,
    Error = 20,
}

/// <summary>Parsed kind-19 mode-snapshot payload: UTF-8 JSON with phase, platform, base64 termios bytes,
/// descriptor flags and window size, captured on the launcher's retained slave descriptor.</summary>
public sealed record PtyModeSnapshot(
    string Phase,
    string Platform,
    byte[]? Termios,
    int? DescriptorGetFl,
    int? DescriptorGetFd,
    int WindowRows,
    int WindowCols,
    int WindowXPixel,
    int WindowYPixel,
    string? Error)
{
    public static PtyModeSnapshot Parse(ReadOnlySpan<byte> json)
    {
        using var doc = JsonDocument.Parse(json.ToArray());
        var root = doc.RootElement;
        var phase = root.GetProperty("phase").GetString() ?? "";
        var platform = root.GetProperty("platform").GetString() ?? "";
        byte[]? termios = root.TryGetProperty("termios", out var t) ? Convert.FromBase64String(t.GetString()!) : null;
        int? getfl = null, getfd = null;
        int rows = 0, cols = 0, xpixel = 0, ypixel = 0;
        if (root.TryGetProperty("descriptor", out var descriptor))
        {
            getfl = descriptor.GetProperty("getfl").GetInt32();
            getfd = descriptor.GetProperty("getfd").GetInt32();
        }
        if (root.TryGetProperty("window", out var window))
        {
            rows = window.GetProperty("rows").GetInt32();
            cols = window.GetProperty("cols").GetInt32();
            xpixel = window.GetProperty("xpixel").GetInt32();
            ypixel = window.GetProperty("ypixel").GetInt32();
        }
        var error = root.TryGetProperty("error", out var e) ? e.GetString() : null;
        return new PtyModeSnapshot(phase, platform, termios, getfl, getfd, rows, cols, xpixel, ypixel, error);
    }
}
