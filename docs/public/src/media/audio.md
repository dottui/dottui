# Audio

`DotTui.Audio` is an independent PCM mixer and native playback engine. It has no dependency on the rest of dotTUI's rendering - you can use it in a terminal application or standalone. Compressed formats (MP3, FLAC, Ogg Vorbis, Ogg Opus, AAC) are an opt-in extra via `DotTui.Audio.FFmpeg`, described at the end of this chapter.

## Format and sources

```csharp
public readonly record struct AudioFormat
{
    public int SampleRate { get; }
    public int Channels { get; }
    public SpeakerMask ChannelMask { get; }
    public AudioFormat(int sampleRate, int channels, SpeakerMask channelMask);
}
```

The constructor validates bounds itself: `SampleRate` must be 8,000–192,000 Hz, `Channels` 1–8, and if `ChannelMask` is set its popcount must equal `Channels` - anything outside those bounds throws `AudioFormatException` at construction, not at first use.

```csharp
public interface IAudioSource : IAsyncDisposable
{
    AudioFormat Format { get; }
    bool CanSeek { get; }
    long? LengthFrames { get; }
    ValueTask<int> ReadFramesAsync(Memory<float> interleavedSamples, CancellationToken cancellationToken = default);
    ValueTask SeekAsync(long frame, CancellationToken cancellationToken = default);
}
public interface IAudioSink : IAsyncDisposable
{
    AudioFormat Format { get; }
    ValueTask WriteFramesAsync(ReadOnlyMemory<float> interleavedSamples, CancellationToken cancellationToken = default);
}
```

`PcmSource` wraps an in-memory interleaved `float` buffer as a seekable `IAudioSource`. `WavDecoder` is itself an `IAudioSource`: `WavDecoder.OpenAsync` reads a RIFF or RF64 WAVE stream (integer PCM of any bit depth and IEEE float, including `WAVEFORMATEXTENSIBLE` channel masks, little-endian) into memory and reads from it like a `PcmSource`; `MemoryAudioSink` is the in-memory `IAudioSink` used by tests, clamping every written sample into `[-1, 1]` and replacing non-finite samples with zero.

## The mixer

```csharp
public sealed record AudioOptions
{
    public AudioFormat Format { get; init; } = new(48000, 2, SpeakerMask.FrontLeft | SpeakerMask.FrontRight);
    public int MaxVoices { get; init; } = 32;
    public int BlockFrames { get; init; } = 1024;
    public AudioBackend Backend { get; init; } = AudioBackend.Default;   // Default, Alsa, PulseAudio, WinMm, AudioQueue
}

public enum AudioEngineState { Open, Faulted, Disposed }

public sealed class AudioEngine : IAsyncDisposable
{
    public static ValueTask<AudioEngine> OpenAsync(AudioOptions options, CancellationToken cancellationToken = default);
    public AudioFormat Format { get; }          // what the device actually opened with
    public AudioBackend Backend { get; }        // the backend that opened
    public AudioEngineState State { get; }
    public int Underruns { get; }               // blocks where the device could not be fed in time
    public Voice Play(IAudioSource source, float gain = 1f, float pan = 0f);
    public ValueTask<int> MixAsync(Memory<float> output, CancellationToken cancellationToken = default);
    public ValueTask ReopenAsync(CancellationToken cancellationToken = default);
    public event Action? Faulted;
}
```

`Play` starts a voice and returns a `Voice` handle for controlling it. It resamples automatically when the source's sample rate differs from the engine's mix rate, and downmixes automatically when its channel count differs. Once `AudioOptions.MaxVoices` voices are already playing, a further `Play` call throws `AudioVoiceLimitException` - the engine never silently steals an existing voice to make room.

```csharp
public sealed class Voice
{
    public float Gain { get; set; }
    public float Pan { get; set; }
    public event Action? Completed;
    public event Action<Exception>? Error;
    public void Pause();
    public void Resume();
    public void Stop();
    public ValueTask SeekAsync(long frame, CancellationToken cancellationToken = default);
}
```

`Gain` must be finite and non-negative; `Pan` must be finite and within `[-1, 1]` - both validate on assignment, throwing `ArgumentOutOfRangeException` rather than clamping silently. `Stop()` rewinds a seekable source back to frame 0 and resets its resampler state (matching "stop rewinds seekable sources and resets voice state"); a non-seekable source is simply marked stopped and removed on the next mix pass. `Completed` fires exactly once, on the mixing call that first drains the source (never mid-callback); `Error` fires once if reading the source throws, and the voice is then removed.

### Resampling

Sample-rate conversion runs through an internal 32-tap windowed-sinc polyphase resampler with 1,024 phases, its cutoff narrowed below Nyquist when downsampling to attenuate aliasing, and its 32 coefficients per phase normalised to unity gain. It maintains a persistent buffer of already-fetched source frames so each mix pass only requests the incremental new frames a previous call's look-ahead didn't already buffer, compacting away frames no future call could still need.

### Native output backends

`AudioEngine.OpenAsync` selects a backend for the current OS and opens it:

```csharp
if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))       // PulseAudio (PulseAudioSink), then ALSA (AlsaAudioSink)
if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))     // WinMM (WinMmAudioSink)
if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))         // AudioQueue (AudioQueueSink)
```

- **`PulseAudioSink`** (Linux, `libpulse-simple.so.0`) is tried first on Linux and also reaches PipeWire (`pipewire-pulse`) and WSLg. The server resamples and remixes, so the sink's format is exactly the requested one. Set `AudioOptions.Backend` to force a single backend with no fallback; `AudioEngine.Backend` reports which one opened. If every Linux backend fails, one `AudioUnavailableException` carries both reasons.
- **`AlsaAudioSink`** (Linux, `libasound.so.2`) opens the PCM device non-blocking and negotiates `SND_PCM_FORMAT_FLOAT_LE`, so the engine's own interleaved `float` buffers pass through byte-for-byte with no format conversion. A single dedicated worker thread owns the native `snd_pcm_t` handle for its whole lifetime (ALSA handles aren't safe to call concurrently); backpressure is handled by polling ALSA's own poll descriptors rather than spinning, and underruns/suspension are recovered via `snd_pcm_prepare`/`snd_pcm_resume`.
- **`WinMmAudioSink`** (Windows, `winmm.dll`) uses the classic Win32 `waveOut` API with hand-mirrored `WAVEFORMATEX`/`WAVEHDR` struct layouts.
- **`AudioQueueSink`** (macOS, CoreAudio `AudioQueue`) opens an output queue configured for packed 32-bit interleaved float PCM, again matching the engine's internal mix format with no sample conversion required.

### Explicit failure, never a silent fallback

If no native device is available - no ALSA device, no WinMM device, no AudioQueue device, or a platform with no backend implemented at all - `OpenAsync` throws:

```csharp
public sealed class AudioUnavailableException : InvalidOperationException
{
    public string Backend { get; }
    public string NativeReason { get; }
}
```

This is deliberate: `AudioEngine.OpenAsync`'s own doc comment states it "never silently substitutes `MemoryAudioSink`" on failure. An application that needs audio must handle `AudioUnavailableException` explicitly (for example, disabling audio-dependent UI) rather than the framework quietly playing to nowhere. If the backend later faults mid-session (e.g. device loss), the engine raises `Faulted` and moves to `AudioEngineState.Faulted`; `ReopenAsync` retries opening the backend, but only when called explicitly - never automatically.

## Optional compressed codecs via `DotTui.Audio.FFmpeg`

> **Experimental.** `DotTui.Audio.FFmpeg` is marked `[Experimental("DOTTUI003")]` in this beta: its API may change without the notice the rest of the framework gets. Using it is a compile error until you opt in, with `<NoWarn>$(NoWarn);DOTTUI003</NoWarn>` in the project file or `#pragma warning disable DOTTUI003` in the file. See [Experimental packages](../installation.md#experimental-packages).

PCM/WAV playback needs nothing beyond `DotTui.Audio`. Compressed formats are a separate, optional package that shells out to a **user-installed FFmpeg executable**: the optional `DotTui.Audio.FFmpeg` package invokes it for MP3, FLAC, Ogg Vorbis, Ogg Opus, AAC/ADTS and AAC/M4A. There is no bundled FFmpeg or native codec binary, no automatic download, no shell invocation, and no transitive dependency from the UI core. dotTUI never ships, downloads, or invokes a shell to find FFmpeg; you supply its path.

```csharp
public sealed record FfmpegDecoderOptions
{
    public required string ExecutablePath { get; init; }
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan OpenTimeout { get; init; } = TimeSpan.FromSeconds(10);    // process start to first PCM byte
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);    // the whole decode
    public long MaxInputBytes { get; init; } = 1L << 30;
    public int MaxDiagnosticBytes { get; init; } = 64 * 1024;                 // retained stderr tail
    public string? TempDirectory { get; init; }
}

public class FfmpegAudioSource : IAudioSource
{
    public static ValueTask<IAudioSource> OpenFileAsync(string path, FfmpegDecoderOptions options, CancellationToken cancellationToken = default);
    public static ValueTask<IAudioSource> OpenStreamAsync(Stream stream, FfmpegDecoderOptions options, bool leaveOpen = false, CancellationToken cancellationToken = default);
}
```

`ExecutablePath` must be an absolute path - `FfmpegAudioSource` rejects a relative path up front rather than resolving it against `PATH` itself, so which `ffmpeg` runs is always explicit. `OpenFileAsync`/`OpenStreamAsync` sniff the container from a bounded byte prefix (never the file extension: `fLaC` → FLAC, `OggS` → Ogg, `ID3`/MPEG sync → MP3, MPEG sync with a reserved layer field → ADTS AAC, `ftyp` box → M4A), then probe the configured executable's `-decoders` output and require at least one matching decoder implementation before spawning a real decode - an unsupported container or a build of FFmpeg missing the needed decoder throws `AudioDecoderUnavailableException` (`Executable`, `Container`, `Decoder`) instead of attempting a decode that would fail less clearly.

The actual decode process is invoked with an explicit whitelist argv, never a shell:

```csharp
"-nostdin", "-hide_banner", "-loglevel", "error", "-xerror",
"-err_detect", "crccheck+bitstream+buffer+explode",
"-protocol_whitelist", "file,pipe",
"-format_whitelist", /* e.g. "mp3", "flac", "ogg", "aac", "mov" */,
"-codec_whitelist", /* the specific decoder names required for the sniffed container */,
"-i", path, "-map", "0:a:0", "-vn", "-sn", "-dn",
"-ac", "2", "-ar", "48000", "-c:a", "pcm_f32le", "-f", "f32le", "pipe:1"
```

For M4A specifically, `-enable_drefs 0 -use_absolute_path 0` locks down external file references a malicious MOV/M4A container could otherwise point at another file on disk. Decoded PCM streams out over stdout as raw interleaved float32 at a fixed 48 kHz stereo; stderr is drained concurrently on a bounded tail (so a paused PCM consumer can never deadlock the child on a full pipe buffer) and retained only for diagnostics. A non-zero exit throws `FfmpegProcessException` (`Stage`, `ExitCode`, `DiagnosticTail`).

`OpenStreamAsync` spools the input stream to a temporary file first (bounded by `MaxInputBytes`, throwing `InvalidDataException` if exceeded) because FFmpeg needs a seekable file for accurate format probing; that spool file is always deleted - on success, on a thrown exception, and on cancellation/timeout, which also kills the still-running FFmpeg process tree rather than leaving it orphaned.

The resulting `IAudioSource` plugs straight into `AudioEngine.Play` like any other source. From the mixer's perspective, an FFmpeg-decoded MP3 and an in-memory `PcmSource` are indistinguishable once decoding has finished.

### Streaming from a file or URL

`FfmpegAudioSource` buffers the whole decode in memory, which suits a sound effect and not a long track or an internet stream. `FfmpegStreamingAudioSource` decodes incrementally into a bounded ring instead:

```csharp
public sealed record FfmpegStreamOptions
{
    public required string ExecutablePath { get; init; }
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan OpenTimeout { get; init; } = TimeSpan.FromSeconds(15);     // until the preroll is buffered
    public TimeSpan PrerollDuration { get; init; } = TimeSpan.FromSeconds(1);  // buffered before OpenAsync returns
    public TimeSpan BufferAhead { get; init; } = TimeSpan.FromSeconds(30);     // ring capacity, at least 1 s
    public int MaxDiagnosticBytes { get; init; } = 64 * 1024;
    public IReadOnlyDictionary<string, string> HttpHeaders { get; init; }      // User-Agent goes to -user_agent
}

public enum FfmpegContainer { Unsupported, Mp3, Flac, Ogg, AdtsAac, M4a }

public sealed class FfmpegStreamingAudioSource : IAudioSource
{
    public static ValueTask<FfmpegStreamingAudioSource> OpenAsync(Uri input, FfmpegContainer container, FfmpegStreamOptions options, CancellationToken cancellationToken = default);
    public long PositionFrames { get; }   // frames actually delivered, silence padding excluded
    public bool IsBuffering { get; }      // the last read had to pad with silence
}
```

`input` is an absolute `file`, `http` or `https` URI. Unlike `OpenFileAsync` it does not sniff HTTP content: you declare the `container`, and FFmpeg's format whitelist enforces it. For a `file` URI the first bytes are sniffed and must match the declared container (`AudioDecoderUnavailableException` with `container-mismatch` otherwise), and a symbolic link is refused with `FfmpegProcessException`. The protocol whitelist is narrowed to the input's scheme (`file`, `http,tcp` or `https,tls,tcp`), HTTP inputs reconnect on network errors, and `HttpHeaders` are sent with the request. `OpenAsync` returns once `PrerollDuration` of audio is buffered (`TimeoutException` after `OpenTimeout`); FFmpeg is back-pressured when the ring holds `BufferAhead`. Output is the same 48 kHz stereo float32 as the buffered source. The source is seekable: `SeekAsync` restarts FFmpeg at the target with an input-side seek. `LengthFrames` is `null` until a decode has reached the end of the stream, and a read that finds the ring empty before then is padded with silence and sets `IsBuffering`.
