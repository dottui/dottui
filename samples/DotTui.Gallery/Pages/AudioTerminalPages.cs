// SPDX-License-Identifier: MIT

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using DotTui;
using DotTui.Audio;
using DotTui.Terminal.Emulation;
using DotTui.Terminal.Pty;
using DotTui.Widgets;
using DotTui.Styling;

namespace DotTui.Gallery.Pages;

/// <summary>Demonstrates interactive waveform playback, WAV decoding, FFmpeg decoding, live gain
/// and frequency controls, and honest reporting when the host has no audio device.</summary>
public sealed class AudioControlsPage : Component
{
    private const int SampleRate = 44100;
    private const double DurationSeconds = 3;
    private readonly RichLabel _status = new(new RoleText("Pick a source, then Play. Volume is live; frequency applies on Play.", Theme.Caption));
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 1, Value = 0.5, Step = 0.05 };
    private readonly Slider _frequency = new() { Minimum = 110, Maximum = 880, Value = 440, Step = 55 };
    private readonly PlaybackMeter _meter;
    private AudioEngine? _engine;
    private Voice? _voice;
    private Waveform _waveform = Waveform.Sine;
    private readonly CancellationTokenSource _refresh = new();

    /// <summary>Creates the playback meter used to show elapsed playback progress.</summary>
    public AudioControlsPage() => _meter = new PlaybackMeter(() => _voice);

    protected override void OnMounted()
    {
        base.OnMounted();
        _ = Application.RunBackground(async token =>
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), token).ConfigureAwait(false);
                await Application.Dispatcher.InvokeAsync(() => { Invalidate(); return ValueTask.CompletedTask; }, token).ConfigureAwait(false);
            }
        }, _refresh.Token);
    }

    protected override void OnUnmounted()
    {
        _refresh.Cancel();
        base.OnUnmounted();
    }
    protected override Control CreateContent()
    {
        var playCommand = new Command("audio.play", PlayAsync, "Play selected source");
        var stopCommand = new Command("audio.stop", StopAsync, "Stop playback", canExecute: () => _voice is not null);
        var chooseSine = new Command("audio.sine", _ => { Choose(Waveform.Sine); return ValueTask.CompletedTask; }, "Sine");
        var chooseSquare = new Command("audio.square", _ => { Choose(Waveform.Square); return ValueTask.CompletedTask; }, "Square");
        var chooseSaw = new Command("audio.saw", _ => { Choose(Waveform.Saw); return ValueTask.CompletedTask; }, "Saw");
        var chooseWav = new Command("audio.wav", _ => { Choose(Waveform.Wav); return ValueTask.CompletedTask; }, "Decoded WAV");
        var chooseFfmpeg = new Command("audio.ffmpeg", _ => { Choose(Waveform.Ffmpeg); return ValueTask.CompletedTask; }, "FFmpeg decode");

        return new Column([
            new Card("Audio source", new Column([
                new Row([
                    new Button("Sine", chooseSine),
                    new Button("Square", chooseSquare),
                    new Button("Saw", chooseSaw),
                    new Button("WAV", chooseWav),
                    new Button("FFmpeg", chooseFfmpeg),
                ]) { LayoutStyle = new LayoutStyle { Gap = 1 } },
                new Row([new Button("Play", playCommand), new Button("Stop", stopCommand)]) { LayoutStyle = new LayoutStyle { Gap = 2 } },
                _status,
            ]) { LayoutStyle = new LayoutStyle { Gap = 1 } }),
            new Card("Controls", new Column([
                new Row([new RichLabel(new RoleText("Volume", Theme.Caption)), _volume]) { LayoutStyle = new LayoutStyle { Gap = 1 } },
                new Row([new RichLabel(new RoleText("Frequency", Theme.Caption)), _frequency]) { LayoutStyle = new LayoutStyle { Gap = 1 } },
                new GainSyncControl(_volume, () => _voice) { LayoutStyle = new LayoutStyle { Height = 1 } },
            ]) { LayoutStyle = new LayoutStyle { Gap = 1 } }),
            new Card("Elapsed playback (approx.)", _meter),
        ]);
    }

    private void Choose(Waveform waveform)
    {
        _waveform = waveform;
        _status.Text = new RoleText($"Selected {WaveformName(waveform)}. Press Play to decode and play.", Theme.Fg(Theme.Accent));
        Invalidate();
    }

    private async ValueTask PlayAsync(CancellationToken token)
    {
        IAudioSource? source = null;
        try
        {
            _voice?.Stop();
            _voice = null;
            _meter.Stop();
            source = await CreateSourceAsync(_waveform, (float)_frequency.Value, token).ConfigureAwait(false);
            if (_engine is null)
            {
                _engine = await AudioEngine.OpenAsync(new AudioOptions(), token).ConfigureAwait(false);
                var engine = _engine;
                Own(new DisposeAction(() => engine.DisposeAsync().AsTask().GetAwaiter().GetResult()));
            }


            _voice = _engine.Play(source, (float)_volume.Value);
            source = null;
            _meter.Start();
            _status.Text = new RoleText($"Playing {WaveformName(_waveform)} at {_frequency.Value:0} Hz; {_engine.Format.SampleRate} Hz / {_engine.Format.Channels} channels.", Theme.Fg(Theme.Success));
        }
        catch (DotTui.Audio.FFmpeg.AudioDecoderUnavailableException ex)
        {
            _status.Text = new RoleText($"FFmpeg probe unavailable: {ex.Executable} / {ex.Container} / {ex.Decoder}", Theme.Fg(Theme.Danger));
        }
        catch (AudioUnavailableException ex)
        {
            _status.Text = new RoleText($"Audio unavailable: {ex.Backend}: {ex.NativeReason}", Theme.Fg(Theme.Danger));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _status.Text = new RoleText($"{WaveformName(_waveform)} unavailable: {ex.Message}", Theme.Fg(Theme.Danger));
        }
        finally
        {
            if (source is not null) await source.DisposeAsync().ConfigureAwait(false);
            Invalidate();
        }
    }

    private async ValueTask<IAudioSource> CreateSourceAsync(Waveform waveform, float frequency, CancellationToken token)
    {
        if (waveform == Waveform.Ffmpeg)
        {
            var executable = FindFfmpeg();
            if (executable is null)
                throw new InvalidOperationException("FFmpeg unavailable: no ffmpeg executable was found on PATH.");

            var wav = CreateWaveBytes(Waveform.Sine, frequency);
            var flac = await EncodeFlacAsync(executable, wav, token).ConfigureAwait(false);
            await using var input = new MemoryStream(flac, writable: false);
            return await DotTui.Audio.FFmpeg.FfmpegAudioSource.OpenStreamAsync(
                input, new DotTui.Audio.FFmpeg.FfmpegDecoderOptions { ExecutablePath = executable },
                leaveOpen: true, cancellationToken: token).ConfigureAwait(false);
        }

        if (waveform == Waveform.Wav)
        {
            await using var input = new MemoryStream(CreateWaveBytes(Waveform.Sine, frequency), writable: false);
            return await WavDecoder.OpenAsync(input, token).ConfigureAwait(false);
        }

        var format = new AudioFormat(SampleRate, 1, SpeakerMask.None);
        var samples = CreateSamples(waveform, frequency);
        return new PcmSource(format, samples);
    }

    private static float[] CreateSamples(Waveform waveform, float frequency)
    {
        var samples = new float[(int)(SampleRate * DurationSeconds)];
        for (var i = 0; i < samples.Length; i++)
        {
            var phase = (2 * Math.PI * frequency * i / SampleRate) % (2 * Math.PI);
            samples[i] = waveform switch
            {
                Waveform.Square => phase < Math.PI ? 0.25f : -0.25f,
                Waveform.Saw => (float)((phase / Math.PI - 1) * 0.25),
                _ => (float)(Math.Sin(phase) * 0.25),
            };
        }
        return samples;
    }

    private static byte[] CreateWaveBytes(Waveform waveform, float frequency)
    {
        var samples = CreateSamples(waveform, frequency);
        var dataBytes = samples.Length * sizeof(short);
        using var output = new MemoryStream(44 + dataBytes);
        using var writer = new BinaryWriter(output);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (var sample in samples)
            writer.Write((short)Math.Clamp((int)(sample * short.MaxValue), short.MinValue, short.MaxValue));
        return output.ToArray();
    }

    private static async Task<byte[]> EncodeFlacAsync(string executable, byte[] wav, CancellationToken token)
    {
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "-v", "error", "-f", "wav", "-i", "pipe:0", "-c:a", "flac", "-f", "flac", "pipe:1" })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start FFmpeg.");
        using var encoded = new MemoryStream();
        var outputTask = process.StandardOutput.BaseStream.CopyToAsync(encoded, token);
        var errorTask = process.StandardError.ReadToEndAsync(token);
        await process.StandardInput.BaseStream.WriteAsync(wav, token).ConfigureAwait(false);
        process.StandardInput.Close();
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        await outputTask.ConfigureAwait(false);
        var error = await errorTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"FFmpeg could not generate the in-memory FLAC stream: {error.Trim()}");
        return encoded.ToArray();
    }

    private static string? FindFfmpeg()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private ValueTask StopAsync(CancellationToken token)
    {
        _voice?.Stop();
        _voice = null;
        _meter.Stop();
        _status.Text = new RoleText("Stopped.", Theme.Caption);
        Invalidate();
        return ValueTask.CompletedTask;
    }

    private static string WaveformName(Waveform waveform) => waveform switch
    {
        Waveform.Sine => "sine tone",
        Waveform.Square => "square tone",
        Waveform.Saw => "sawtooth tone",
        Waveform.Wav => "generated WAV",
        _ => "FFmpeg-decoded generated FLAC",
    };

    private enum Waveform { Sine, Square, Saw, Wav, Ffmpeg }

    private sealed class GainSyncControl(Slider slider, Func<Voice?> voice) : Control
    {
        protected override DesiredSize MeasureCore(MeasureConstraint constraint) => new(constraint.MaxWidth ?? 1, 1);
        protected override void RenderCore(Frame frame)
        {
            if (Bounds.Width > 0 && Bounds.Height > 0 && voice() is { } playing)
                playing.Gain = (float)slider.Value;
        }
    }

    private sealed class PlaybackMeter(Func<Voice?> voice) : Control
    {
        private readonly Stopwatch _clock = new();
        protected override DesiredSize MeasureCore(MeasureConstraint constraint) => new(constraint.MaxWidth ?? 1, 1);
        public void Start() => _clock.Restart();
        public void Stop() => _clock.Stop();
        protected override void RenderCore(Frame frame)
        {
            if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
            var progress = Math.Clamp(_clock.Elapsed.TotalSeconds / DurationSeconds, 0, 1);
            frame.Render(new ProgressBar { Value = progress, FilledStyle = ThemeStyle(ThemeToken.Accent), EmptyStyle = ThemeStyle(ThemeToken.TextMuted) }, Bounds);
            if (progress >= 1 && voice() is not null)
                _clock.Stop();
        }
    }

    /// <summary>Adapts a plain cleanup action into an <see cref="IDisposable"/>, used here to
    /// synchronously dispose the async-only <see cref="AudioEngine"/> when the page unmounts.</summary>
    private sealed class DisposeAction(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

/// <summary>Runs a real login-less shell on a pseudo-terminal through <see cref="EmbeddedProcess"/> and shows
/// it in an interactive <see cref="TerminalView"/>: typing, arrow keys, Ctrl+C, resizing and full-screen
/// programs such as <c>vim</c> all work. Honestly reports the failure if no shell can be started on this host.</summary>
public sealed class TerminalDemoPage : Component
{
    /// <summary>Control+] is claimed here, before the focused terminal sees it, because the shell owns every other key including Tab and Escape.</summary>
    private const string LeaveKey = "]";

    private static string ShellPath()
    {
        if (OperatingSystem.IsWindows()) return "cmd.exe";
        return Environment.GetEnvironmentVariable("SHELL") is { Length: > 0 } shell && File.Exists(shell) ? shell : "/bin/sh";
    }

    protected override Control CreateContent()
    {
        var shell = ShellPath();
        EmbeddedProcess process;
        try
        {
            process = EmbeddedProcess.Start(new PtyStartInfo(shell, [], new Size(78, 20)));
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return new Column([
                new Card("Unavailable", new Caption($"Terminal demo unavailable: could not start {shell} on a pseudo-terminal: {ex.Message}")
                {
                    TextTone = Theme.Fg(Theme.Danger),
                }),
            ]);
        }

        Own(new DisposeAction(() => process.DisposeAsync().AsTask().GetAwaiter().GetResult()));
        var terminalView = new TerminalView(process) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } };
        return new Column([
            new Card(Path.GetFileName(shell), terminalView) { LayoutStyle = new LayoutStyle { FlexGrow = 1 } },
            new ProcessStatusLabel(process),
        ])
        { LayoutStyle = new LayoutStyle { Gap = 1 } };
    }

    /// <summary>Tunnel pass: runs before the focused terminal gets the key, so Ctrl+] always leaves the shell and
    /// returns focus to the previous focusable control (the page list).</summary>
    protected override bool OnPreviewKey(KeyEvent e)
    {
        if (e.Action == KeyAction.Press && e.Modifiers.HasFlag(KeyModifiers.Control) && e.Text == LeaveKey)
        {
            Application.FocusNext(backward: true);
            return true;
        }
        return false;
    }

    /// <summary>Adapts a plain cleanup action into an <see cref="IDisposable"/> so the page can synchronously
    /// dispose the async-only <see cref="EmbeddedProcess"/> when it unmounts.</summary>
    private sealed class DisposeAction(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    /// <summary>Reports the child's real, current state: running, or its exit code once <see cref="EmbeddedProcess.Completion"/> completes.</summary>
    private sealed class ProcessStatusLabel(EmbeddedProcess process) : GalleryControl
    {
        protected override DesiredSize MeasureCore(MeasureConstraint available) => new(available.MaxWidth ?? 50, 1);

        protected override void RenderCore(Frame frame)
        {
            var exited = process.Completion.IsCompletedSuccessfully;
            var text = exited
                ? $"Shell exited with code {process.Completion.Result}."
                : $"Shell running (pid {process.Process.ProcessId}). Ctrl+] leaves the terminal; Ctrl+Q quits the gallery.";
            var colour = !exited || process.Completion.Result == 0 ? Theme.Success : Theme.Danger;
            frame.Render(new Text(text, ToneStyle(Theme.Fg(colour))), Bounds);
        }
    }
}
