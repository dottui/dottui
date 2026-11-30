// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DotTui.TestInfrastructure;

/// <summary>Locates the repository and compiles <c>tests/native/pty-launcher.c</c> on demand (cached by
/// source mtime), matching the <c>artifacts/native/&lt;rid&gt;/pty-launcher</c> output path convention
/// <c>tools/DotTui.Verify</c>'s <c>native-fixtures</c> subcommand also writes to, so a prior Verify run
/// and this test-side build reuse the same binary instead of maintaining two build paths.</summary>
public static class NativePtyLauncher
{
    public static string SourcePath => Path.Combine(RepoRoot.Value, "tests", "native", "pty-launcher.c");

    private static readonly Lazy<string> RepoRoot = new(FindRepoRoot);
    private static readonly SemaphoreSlim BuildLock = new(1, 1);

    public static async Task<string> EnsureBuiltAsync(string? rid = null, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("pty-launcher.c targets POSIX (Unix PTY); use the ConPTY fixture on Windows.");
        rid ??= RuntimeInformation.RuntimeIdentifier;
        var outputDir = Path.Combine(RepoRoot.Value, "artifacts", "native", rid);
        var binaryPath = Path.Combine(outputDir, "pty-launcher");

        await BuildLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(binaryPath) && File.GetLastWriteTimeUtc(binaryPath) >= File.GetLastWriteTimeUtc(SourcePath))
                return binaryPath;

            Directory.CreateDirectory(outputDir);
            var psi = new ProcessStartInfo("cc") { UseShellExecute = false, RedirectStandardError = true };
            psi.ArgumentList.Add("-O2");
            psi.ArgumentList.Add(SourcePath);
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(binaryPath);
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("cc failed to start while compiling the PTY launcher fixture.");
            var stderr = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"cc exited {process.ExitCode} compiling {SourcePath}:\n{stderr}");
            return binaryPath;
        }
        finally { BuildLock.Release(); }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DotTui.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException($"Could not locate DotTui.slnx by walking up from {AppContext.BaseDirectory}.");
    }
}
