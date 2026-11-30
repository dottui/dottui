# Security policy

## Supported versions

dotTUI is pre-release. Only the latest commit on `main` gets security fixes.

## Reporting a vulnerability

Don't open a public issue. Use GitHub's private vulnerability reporting on
[dottui/dottui](https://github.com/dottui/dottui/security/advisories/new), or email
[mark@dottui.net](mailto:mark@dottui.net) with "dotTUI security" in the subject.

Include the affected package and commit, what an attacker can do, and a minimal reproduction.

You'll get an acknowledgement within 7 days. I'll aim to give you a fix or a plan within 30 days
and will credit you in the advisory unless you'd rather I didn't. This is a one-person project,
so those are targets, not guarantees.

## What counts

Most relevant here:

- Parsers fed untrusted input: terminal input and escape sequences, image decoders (PNG, JPEG, GIF, BMP, QOI), CommonMark/GFM, WAV.
- Crashes, hangs or unbounded memory from malformed input.
- Unsafe code in `DotTui`, `DotTui.Graphics` and `DotTui.Audio`, and the native interop.
- Escape-sequence injection through text dotTUI renders.
- `DotTui.Audio.FFmpeg` passing attacker-controlled arguments to the `ffmpeg` process.

Out of scope: bugs in FFmpeg itself, and anything that needs an attacker who already controls
your process or terminal.
