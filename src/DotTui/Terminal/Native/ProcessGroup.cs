// SPDX-License-Identifier: MIT

namespace DotTui.Terminal.Native;

/// <summary>Stops the calling process's whole process group, as a shell does for a job when the user presses Ctrl+Z.</summary>
internal static class ProcessGroup
{
    /// <summary>Sends SIGSTOP to the caller's process group (<c>kill(0, SIGSTOP)</c>) and returns once the group has been continued again. SIGSTOP rather than SIGTSTP: SIGTSTP is caught by the POSIX
    /// transports, whose handler re-enters raw mode on their read thread and would race the session's own restore; SIGSTOP is not catchable, so every thread stops and the shell sees an ordinary stopped
    /// job. A signal sent to a process is dequeued by whichever of its threads the kernel picks, so the calling thread could run on for a moment after <c>kill</c> returns and touch the terminal before
    /// the stop. On Linux the caller therefore waits until the signal has left the process's pending set (see <see cref="WaitUntilStopIsTaken"/>). It must not raise a second SIGSTOP on itself to force
    /// the matter: when the first stop lands before the second is raised, the second fires after the continue and the job stops again as soon as the user resumes it.</summary>
    /// <returns>True when the signal was delivered; false on Windows, where there is no process group to stop, or when the call failed.</returns>
    public static bool TryStop()
    {
        if (OperatingSystem.IsLinux())
        {
            if (LinuxNative.kill(0, LinuxNative.SigStop) != 0) return false;
            WaitUntilStopIsTaken();
            return true;
        }
        if (OperatingSystem.IsMacOS())
        {
            // One stop only. A second one raised on this thread fires after the continue, and the job stops again as soon as the user runs fg.
            return DarwinNative.kill(0, DarwinNative.SigStop) == 0;
        }
        return false;
    }

    /// <summary>Returns once the SIGSTOP sent to this process is no longer pending, which is after the stop and the continue that ends it. The kernel takes a pending SIGSTOP and marks every thread of the
    /// process to stop in one step, under the lock that reading <c>/proc/self/status</c> also takes. So a read that shows the signal gone was made by a thread already marked, and that thread stops as
    /// the read returns to user mode; it gets back here only when the process is continued. A continue also discards a stop that is still pending, which ends the wait the same way.</summary>
    private static void WaitUntilStopIsTaken()
    {
        const ulong stopBit = 1UL << (LinuxNative.SigStop - 1);
        var wait = new SpinWait();
        while (true)
        {
            ulong pending;
            try { pending = SharedPendingSignals(File.ReadAllText("/proc/self/status")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; } // no /proc: nothing to wait on, and no second stop either
            if ((pending & stopBit) == 0) return;
            wait.SpinOnce();
        }
    }

    /// <summary>The <c>ShdPnd</c> mask of a <c>/proc/&lt;pid&gt;/status</c> text: the signals pending for the process as a whole, bit <c>n - 1</c> for signal <c>n</c>. Zero when the line is absent.</summary>
    internal static ulong SharedPendingSignals(string status)
    {
        const string key = "ShdPnd:";
        var at = status.IndexOf(key, StringComparison.Ordinal);
        if (at < 0) return 0;
        var line = status.AsSpan(at + key.Length);
        var end = line.IndexOf('\n');
        if (end >= 0) line = line[..end];
        return ulong.TryParse(line.Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var mask) ? mask : 0;
    }
}
