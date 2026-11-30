// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace DotTui.Audio.Alsa;

/// <summary>
/// ALSA (<c>libasound.so.2</c>) backed <see cref="IAudioSink"/> factory for Linux.
/// </summary>
/// <remarks>
/// The PCM handle is opened non-blocking (<see cref="Native.SndPcmNonblock"/>) and negotiated with
/// <c>snd_pcm_set_params</c> using <c>SND_PCM_FORMAT_FLOAT_LE</c>, which lets the managed interleaved
/// <c>float</c> buffers already used throughout <see cref="AudioEngine"/> be handed to ALSA byte-for-byte
/// with no sample-format conversion. A single dedicated worker thread owns the native <c>snd_pcm_t</c>
/// handle for its entire lifetime (ALSA handles are not safe to call concurrently from multiple threads),
/// draining a bounded <see cref="Channel{T}"/> of pending write jobs. Backpressure from a full ALSA ring
/// buffer (<c>-EAGAIN</c>) is handled by polling ALSA's own poll descriptors (<c>snd_pcm_poll_descriptors</c>)
/// together with a self-pipe used purely as a cancellation/shutdown wake source, so the worker thread never
/// spins and <c>DisposeAsync</c> can interrupt a blocked wait promptly. Underruns (<c>-EPIPE</c>) are
/// recovered with <c>snd_pcm_prepare</c>; device suspension (<c>-ESTRPIPE</c>) is recovered with
/// <c>snd_pcm_resume</c> retried up to a capped attempt count before giving up.
/// </remarks>
internal static class AlsaAudioSink
{
    /// <summary>Attempts to open the platform default ALSA playback device for <paramref name="options"/>.</summary>
    public static bool TryOpen(AudioOptions options, out IAudioSink? sink, out string? reason)
        => TryOpen(Environment.GetEnvironmentVariable("DOTTUI_ALSA_DEVICE") ?? "default", options, out sink, out reason);

    /// <summary>Attempts to open the named ALSA PCM device for <paramref name="options"/>. Exposed internally so tests can target a device name directly (e.g. an intentionally invalid one) without relying on environment state.</summary>
    internal static bool TryOpen(string device, AudioOptions options, out IAudioSink? sink, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(device);
        sink = null;
        reason = null;

        if (!OperatingSystem.IsLinux())
        {
            reason = "The ALSA backend is only available on Linux.";
            return false;
        }

        nint pcm;
        int rc;
        try
        {
            Native.SilenceLibraryDiagnostics();
            rc = Native.snd_pcm_open(out pcm, device, Native.SndPcmStreamPlayback, Native.SndPcmNonblock);
        }
        catch (DllNotFoundException ex)
        {
            reason = $"libasound.so.2 could not be loaded: {ex.Message}";
            return false;
        }
        catch (EntryPointNotFoundException ex)
        {
            reason = $"libasound.so.2 is missing an expected export: {ex.Message}";
            return false;
        }

        if (rc < 0)
        {
            reason = $"snd_pcm_open('{device}') failed: {DescribeError(rc)}";
            return false;
        }

        var format = options.Format;
        var latencyMicroseconds = (uint)Math.Clamp((long)options.BlockFrames * 4L * 1_000_000L / format.SampleRate, 10_000, 1_000_000);
        rc = Native.snd_pcm_set_params(
            pcm,
            Native.SndPcmFormatFloatLe,
            Native.SndPcmAccessRwInterleaved,
            (uint)format.Channels,
            (uint)format.SampleRate,
            softResample: 1,
            latencyMicroseconds: latencyMicroseconds);
        if (rc < 0)
        {
            reason = $"snd_pcm_set_params('{device}', {format.Channels}ch@{format.SampleRate}Hz) failed: {DescribeError(rc)}";
            Native.snd_pcm_close(pcm);
            return false;
        }

        if (!NativeAlsaSink.TryCreate(pcm, format, out var created, out var createReason))
        {
            Native.snd_pcm_close(pcm);
            reason = createReason;
            return false;
        }

        sink = created;
        return true;
    }

    internal static string DescribeError(int errnum)
    {
        try
        {
            // snd_strerror returns a pointer into libasound's own static string table - it must
            // never be freed by the caller. Marshalling it as a LibraryImport `string` return
            // would make the source-generated interop code call the string marshaller's Free()
            // on that static pointer (ownership-transfer semantics meant for callee-allocated
            // strings), corrupting the native heap ("free(): invalid pointer"). Reading it back
            // as a raw pointer and copying it out manually avoids freeing anything.
            var ptr = Native.snd_strerror(errnum);
            var message = ptr == 0 ? null : Marshal.PtrToStringUTF8(ptr);
            return string.IsNullOrEmpty(message) ? $"error {errnum}" : $"{message} ({errnum})";
        }
        catch (DllNotFoundException)
        {
            return $"error {errnum}";
        }
        catch (EntryPointNotFoundException)
        {
            return $"error {errnum}";
        }
    }
}

/// <summary>
/// The real <see cref="IAudioSink"/> implementation backing an open ALSA PCM handle. Not exposed outside
/// this assembly; callers only ever see it through <see cref="IAudioSink"/> returned by
/// <see cref="AlsaAudioSink.TryOpen(AudioOptions, out IAudioSink?, out string?)"/>.
/// </summary>
internal sealed class NativeAlsaSink : IAudioSink
{
    private const int MaxEstrpipeRetries = 50;

    private readonly nint _pcm;
    private readonly int _selfPipeRead;
    private readonly int _selfPipeWrite;
    private readonly Channel<WriteJob> _jobs;
    private readonly Thread _worker;
    private volatile bool _closed;

    public AudioFormat Format { get; }

    private NativeAlsaSink(nint pcm, AudioFormat format, int selfPipeRead, int selfPipeWrite)
    {
        _pcm = pcm;
        Format = format;
        _selfPipeRead = selfPipeRead;
        _selfPipeWrite = selfPipeWrite;
        _jobs = Channel.CreateBounded<WriteJob>(new BoundedChannelOptions(4)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "DotTui.Audio.Alsa" };
        _worker.Start();
    }

    internal static bool TryCreate(nint pcm, AudioFormat format, out NativeAlsaSink? sink, out string? reason)
    {
        if (!Native.TryCreateSelfPipe(out var readFd, out var writeFd))
        {
            sink = null;
            reason = "Failed to create the ALSA worker thread's control pipe.";
            return false;
        }

        sink = new NativeAlsaSink(pcm, format, readFd, writeFd);
        reason = null;
        return true;
    }

    public async ValueTask WriteFramesAsync(ReadOnlyMemory<float> interleavedSamples, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Format.Channels <= 0 || interleavedSamples.Length % Format.Channels != 0)
            throw new ArgumentException("Sample count must be a multiple of the format's channel count.", nameof(interleavedSamples));

        var frameCount = interleavedSamples.Length / Format.Channels;
        if (frameCount == 0) return;

        var buffer = ArrayPool<float>.Shared.Rent(interleavedSamples.Length);
        interleavedSamples.Span.CopyTo(buffer);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = new WriteJob(buffer, frameCount, completion, cancellationToken);
        try
        {
            await _jobs.Writer.WriteAsync(job, cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            ArrayPool<float>.Shared.Return(buffer);
            throw new ObjectDisposedException(nameof(NativeAlsaSink));
        }
        catch
        {
            ArrayPool<float>.Shared.Return(buffer);
            throw;
        }

        await completion.Task.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        _jobs.Writer.TryComplete();
        Native.WakeSelfPipe(_selfPipeWrite);
        await Task.Run(() => _worker.Join(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        Native.snd_pcm_close(_pcm);
        Native.close(_selfPipeRead);
        Native.close(_selfPipeWrite);
    }

    private void WorkerLoop()
    {
        var reader = _jobs.Reader;
        while (true)
        {
            WriteJob? job;
            try
            {
                if (!reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult()) break;
                if (!reader.TryRead(out job)) continue;
            }
            catch
            {
                break;
            }

            try
            {
                WriteAll(job.Buffer, job.FrameCount, job.CancellationToken);
                job.Completion.TrySetResult();
            }
            catch (OperationCanceledException)
            {
                job.Completion.TrySetCanceled(job.CancellationToken.IsCancellationRequested ? job.CancellationToken : default);
            }
            catch (Exception ex)
            {
                job.Completion.TrySetException(ex);
            }
            finally
            {
                ArrayPool<float>.Shared.Return(job.Buffer);
            }
        }
    }

    /// <summary>Writes every frame in <paramref name="buffer"/>, retrying on <c>EAGAIN</c> (buffer full, wait for space),
    /// <c>EPIPE</c> (underrun, re-<c>prepare</c>), and <c>ESTRPIPE</c> (suspended, <c>resume</c> with capped retries).</summary>
    private unsafe void WriteAll(float[] buffer, int frameCount, CancellationToken cancellationToken)
    {
        var channels = Format.Channels;
        var offset = 0;
        var estrpipeRetries = 0;

        while (offset < frameCount)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_closed) throw new OperationCanceledException("The ALSA sink was disposed.");

            nint written;
            fixed (float* p = &buffer[offset * channels])
            {
                written = Native.snd_pcm_writei(_pcm, (nint)p, (nuint)(frameCount - offset));
            }

            if (written >= 0)
            {
                offset += (int)written;
                estrpipeRetries = 0;
                continue;
            }

            var error = (int)written;
            switch (error)
            {
                case -Native.EAgain:
                    WaitForWritable(cancellationToken);
                    break;

                case -Native.EPipe:
                    var prepareRc = Native.snd_pcm_prepare(_pcm);
                    if (prepareRc < 0) throw new IOException($"ALSA underrun recovery (snd_pcm_prepare) failed: {AlsaAudioSink.DescribeError(prepareRc)}");
                    break;

                case -Native.EStrPipe:
                    if (++estrpipeRetries > MaxEstrpipeRetries)
                        throw new IOException($"ALSA device remained suspended after {MaxEstrpipeRetries} resume attempts.");
                    int resumeRc;
                    while ((resumeRc = Native.snd_pcm_resume(_pcm)) == -Native.EAgain)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (_closed) throw new OperationCanceledException("The ALSA sink was disposed.");
                        Thread.Sleep(10);
                    }
                    if (resumeRc < 0)
                    {
                        var prepareAfterSuspendRc = Native.snd_pcm_prepare(_pcm);
                        if (prepareAfterSuspendRc < 0) throw new IOException($"ALSA suspend recovery (snd_pcm_prepare) failed: {AlsaAudioSink.DescribeError(prepareAfterSuspendRc)}");
                    }
                    break;

                default:
                    throw new IOException($"snd_pcm_writei failed: {AlsaAudioSink.DescribeError(error)}");
            }
        }
    }

    /// <summary>Blocks the worker thread (via <c>poll(2)</c>, never a busy spin) until ALSA reports the PCM ring
    /// buffer has space, or the self-pipe wakes it for cancellation/shutdown.</summary>
    private unsafe void WaitForWritable(CancellationToken cancellationToken)
    {
        var count = Native.snd_pcm_poll_descriptors_count(_pcm);
        if (count <= 0)
        {
            // No pollable descriptors reported (unusual plugin chain) - fall back to a short sleep
            // rather than a tight retry loop; the outer WriteAll loop re-checks cancellation each pass.
            Thread.Sleep(1);
            return;
        }

        Span<Native.PollFd> stack = stackalloc Native.PollFd[16];
        var owned = count + 1 <= 16 ? default : new Native.PollFd[count + 1];
        var pfds = owned is null ? stack[..(count + 1)] : owned;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_closed) throw new OperationCanceledException("The ALSA sink was disposed.");

            fixed (Native.PollFd* p = pfds)
            {
                var filled = Native.snd_pcm_poll_descriptors(_pcm, p, (uint)count);
                if (filled < 0) throw new IOException($"snd_pcm_poll_descriptors failed: {AlsaAudioSink.DescribeError(filled)}");

                p[count] = new Native.PollFd { Fd = _selfPipeRead, Events = Native.PollIn };

                var rc = Native.poll(p, (nuint)(count + 1), 100);
                if (rc < 0)
                {
                    var errno = Marshal.GetLastPInvokeError();
                    if (errno == Native.EIntr) continue;
                    throw new IOException($"poll(2) failed: errno {errno}");
                }
                if (rc == 0) continue; // timed out; loop back around to re-check cancellation

                if ((p[count].REvents & Native.PollIn) != 0)
                {
                    Native.DrainSelfPipe(_selfPipeRead);
                    if (_closed) throw new OperationCanceledException("The ALSA sink was disposed.");
                }

                ushort revents;
                var revStatus = Native.snd_pcm_poll_descriptors_revents(_pcm, p, (uint)count, &revents);
                if (revStatus < 0) throw new IOException($"snd_pcm_poll_descriptors_revents failed: {AlsaAudioSink.DescribeError(revStatus)}");

                if ((revents & (Native.PollOut | Native.PollErr | Native.PollHup | Native.PollNval)) != 0) return;
            }
        }
    }

    private sealed class WriteJob(float[] buffer, int frameCount, TaskCompletionSource completion, CancellationToken cancellationToken)
    {
        public float[] Buffer { get; } = buffer;
        public int FrameCount { get; } = frameCount;
        public TaskCompletionSource Completion { get; } = completion;
        public CancellationToken CancellationToken { get; } = cancellationToken;
    }
}

/// <summary>Minimal <c>libasound.so.2</c>/<c>libc.so.6</c> P/Invoke surface backing <see cref="AlsaAudioSink"/>.</summary>
internal static partial class Native
{
    private const string LibAsound = "libasound.so.2";
    private const string LibC = "libc.so.6";

    internal const int SndPcmStreamPlayback = 0;
    internal const int SndPcmNonblock = 0x0001;
    internal const int SndPcmFormatFloatLe = 14;
    internal const int SndPcmAccessRwInterleaved = 3;

    internal const short PollIn = 0x0001;
    internal const short PollOut = 0x0004;
    internal const short PollErr = 0x0008;
    internal const short PollHup = 0x0010;
    internal const short PollNval = 0x0020;

    internal const int EIntr = 4;
    internal const int EAgain = 11;
    internal const int EPipe = 32;
    internal const int EStrPipe = 86;

    private const int ONonblock = 0x800;
    private const int OCloExec = 0x80000;

    [StructLayout(LayoutKind.Sequential)]
    internal struct PollFd
    {
        public int Fd;
        public short Events;
        public short REvents;
    }

    [LibraryImport(LibAsound)]
    private static unsafe partial int snd_lib_error_set_handler(delegate* unmanaged<nint, int, nint, int, nint, void> handler);

    /// <summary>Receives libasound's diagnostics and discards them. The C signature is variadic
    /// (<c>file, line, function, err, fmt, ...</c>); a callee that ignores every argument is valid on the
    /// supported ABIs.</summary>
    [UnmanagedCallersOnly]
    private static void DiscardLibraryDiagnostic(nint file, int line, nint function, int err, nint format) { }

    private static int _diagnosticsSilenced;

    /// <summary>Replaces libasound's default error handler, which prints straight to the process's stderr
    /// (the terminal the application is drawing on), with one that discards the text. Failures are still
    /// reported to the caller through return codes and <see cref="AlsaAudioSink.DescribeError"/>.</summary>
    internal static unsafe void SilenceLibraryDiagnostics()
    {
        if (Interlocked.Exchange(ref _diagnosticsSilenced, 1) != 0) return;
        snd_lib_error_set_handler(&DiscardLibraryDiagnostic);
    }

    [LibraryImport(LibAsound, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int snd_pcm_open(out nint pcm, string name, int stream, int mode);

    [LibraryImport(LibAsound)]
    internal static partial int snd_pcm_close(nint pcm);

    [LibraryImport(LibAsound)]
    internal static partial int snd_pcm_prepare(nint pcm);

    [LibraryImport(LibAsound)]
    internal static partial int snd_pcm_resume(nint pcm);

    [LibraryImport(LibAsound)]
    internal static partial int snd_pcm_set_params(nint pcm, int format, int access, uint channels, uint rate, int softResample, uint latencyMicroseconds);

    [LibraryImport(LibAsound)]
    internal static partial nint snd_pcm_writei(nint pcm, nint buffer, nuint size);

    [LibraryImport(LibAsound)]
    internal static partial int snd_pcm_poll_descriptors_count(nint pcm);

    [LibraryImport(LibAsound)]
    internal static unsafe partial int snd_pcm_poll_descriptors(nint pcm, PollFd* pfds, uint space);

    [LibraryImport(LibAsound)]
    internal static unsafe partial int snd_pcm_poll_descriptors_revents(nint pcm, PollFd* pfds, uint nfds, ushort* revents);

    [LibraryImport(LibAsound)]
    internal static partial nint snd_strerror(int errnum);

    [LibraryImport(LibC, SetLastError = true)]
    internal static unsafe partial int pipe2(int* pipefd, int flags);

    [LibraryImport(LibC, SetLastError = true)]
    internal static unsafe partial nint read(int fd, byte* buf, nuint count);

    [LibraryImport(LibC, SetLastError = true)]
    internal static unsafe partial nint write(int fd, byte* buf, nuint count);

    [LibraryImport(LibC, SetLastError = true)]
    internal static partial int close(int fd);

    [LibraryImport(LibC, SetLastError = true)]
    internal static unsafe partial int poll(PollFd* fds, nuint nfds, int timeoutMilliseconds);

    internal static unsafe bool TryCreateSelfPipe(out int readFd, out int writeFd)
    {
        Span<int> fds = stackalloc int[2];
        int rc;
        fixed (int* p = fds) { rc = pipe2(p, ONonblock | OCloExec); }
        if (rc != 0) { readFd = writeFd = -1; return false; }
        readFd = fds[0];
        writeFd = fds[1];
        return true;
    }

    internal static unsafe void WakeSelfPipe(int writeFd)
    {
        byte one = 1;
        write(writeFd, &one, 1);
    }

    internal static unsafe void DrainSelfPipe(int readFd)
    {
        var buffer = stackalloc byte[16];
        while (read(readFd, buffer, 16) > 0)
        {
        }
    }
}
