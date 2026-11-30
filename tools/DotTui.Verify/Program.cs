// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

var command = args.FirstOrDefault() ?? "help";
Directory.CreateDirectory("artifacts");
var rid = GetOption("--rid") ?? System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;

var (status, executionMode, backend, details) = command switch
{
    "native-fixtures" => await CheckNativeFixtures(rid),
    "acceptance" => RunAcceptance(rid),
    "acceptance-release" => ReleaseAcceptance(GetOption("--managed"), GetOption("--native-evidence")),
    "packages" => CheckPackages(GetOption("--packages")),
    "coverage" => CheckCoverage(rid),
    "coverage-ratchet" => CheckCoverageRatchet(rid),
    "perf" => CheckPerf(rid),
    "aot" => CheckAot(rid),
    "consumers" => CheckConsumers(),
    "emulators" => CheckTerminalManifest(GetOption("--manifest") ?? Environment.GetEnvironmentVariable("DOTTUI_TEST_TERMINALS")),
    "audio-devices" => CheckAudioManifest(GetOption("--manifest") ?? Environment.GetEnvironmentVariable("DOTTUI_TEST_AUDIO")),
    "test-prerequisites" => CheckTestPrerequisites(),
    "native-pty" => CheckNativePty(GetOption("--results")),
    _ => ("failed", "JIT", "managed", $"unknown command '{command}'"),
};

var result = new VerifyResult(1, command, status, rid, executionMode, backend, HashManifest(), details);
var json = JsonSerializer.Serialize(result);
File.WriteAllText(Path.Combine("artifacts", command + ".json"), json);
Console.WriteLine(json);
Environment.ExitCode = status == "passed" ? 0 : 1;

string? GetOption(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

string HashManifest()
{
    var path = "eng/acceptance-manifest.json";
    return File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "";
}

// Compiles the pseudo-terminal launcher fixture (pty-launcher.c on Unix, conpty-launcher.c on Windows), then
// actually runs it against a trivial program and verifies it performed a real PTY session (started/before-
// snapshot/child-exit/after-snapshot envelope events, the child's own stdout arriving through the launcher's
// output channel, and a clean launcher teardown) - compiling alone is necessary but not sufficient evidence
// of a real PTY/ConPTY session.
async Task<(string status, string executionMode, string backend, string details)> CheckNativeFixtures(string targetRid)
{
    var windows = OperatingSystem.IsWindows();
    var sourcePath = windows ? "tests/native/conpty-launcher.c" : "tests/native/pty-launcher.c";
    var compiler = FindNativeCompiler();
    if (compiler is null) return ("failed", "JIT", "native", $"no C compiler to build {sourcePath} (tried {string.Join(", ", NativeCompilerCandidates())})");

    var output = Path.Combine("artifacts", "native", targetRid);
    Directory.CreateDirectory(output);
    var binPath = Path.Combine(output, windows ? "conpty-launcher.exe" : "pty-launcher");
    var compilePsi = new ProcessStartInfo(compiler) { UseShellExecute = false, RedirectStandardError = true };
    compilePsi.ArgumentList.Add("-O2");
    compilePsi.ArgumentList.Add(sourcePath);
    compilePsi.ArgumentList.Add("-o");
    compilePsi.ArgumentList.Add(binPath);
    if (windows) compilePsi.ArgumentList.Add("-lkernel32");
    using var compile = Process.Start(compilePsi);
    if (compile is null) return ("failed", "JIT", "native", $"{compiler} failed to start");
    var compileStderr = await compile.StandardError.ReadToEndAsync();
    await compile.WaitForExitAsync();
    if (compile.ExitCode != 0)
    {
        await File.WriteAllTextAsync(Path.Combine(output, "native.json"), JsonSerializer.Serialize(new { compiler, compileExitCode = compile.ExitCode, exercised = false }));
        return ("failed", "JIT", "native", $"{compiler} exited {compile.ExitCode} compiling {sourcePath}: {compileStderr}");
    }
    if (!windows && !File.Exists("/dev/ptmx"))
    {
        await File.WriteAllTextAsync(Path.Combine(output, "native.json"), JsonSerializer.Serialize(new { compiler, compileExitCode = 0, exercised = false, reason = "no /dev/ptmx" }));
        return ("unprovisioned", "JIT", "native", $"{binPath} compiled but /dev/ptmx is absent on this host; cannot exercise a real PTY session");
    }

    // The ConPTY launcher passes the rest of its command line to the child verbatim, so cmd sees one quoted /c string.
    string[] probe = windows ? ["cmd.exe", "/c", "echo native-fixture-probe& exit 0"] : ["/bin/sh", "-c", "echo native-fixture-probe; exit 0"];
    var runPsi = new ProcessStartInfo(binPath) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in probe) runPsi.ArgumentList.Add(arg);
    using var run = Process.Start(runPsi) ?? throw new InvalidOperationException($"{binPath} failed to start");
    _ = run.StandardError.ReadToEndAsync(); // drained so a chatty launcher can never block on a full stderr pipe

    var kindsSeen = new SortedSet<int>();
    var childExitCode = (int?)null;
    var outputText = new StringBuilder();
    var readTask = Task.Run(async () =>
    {
        var stdout = run.StandardOutput.BaseStream;
        var header = new byte[5];
        while (await ReadExactAsync(stdout, header, 5))
        {
            var kind = header[0];
            var length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1));
            var payload = length == 0 ? [] : new byte[length];
            if (length > 0 && !await ReadExactAsync(stdout, payload, (int)length)) break;
            kindsSeen.Add(kind);
            if (kind == 16) outputText.Append(Encoding.UTF8.GetString(payload));
            if (kind == 18 && length >= 4) childExitCode = BinaryPrimitives.ReadInt32LittleEndian(payload);
        }
    });
    using (var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
    { try { await run.WaitForExitAsync(timeoutCts.Token); } catch (OperationCanceledException) { } }
    try { await readTask.WaitAsync(TimeSpan.FromSeconds(5)); } catch { /* best effort */ }
    if (!run.HasExited) { try { run.Kill(entireProcessTree: true); } catch { /* best effort */ } }

    var runExitCode = run.HasExited ? run.ExitCode : (int?)null;
    await File.WriteAllTextAsync(Path.Combine(output, "native.json"), JsonSerializer.Serialize(new
    {
        compiler,
        compileExitCode = 0,
        exercised = true,
        launcherExitCode = runExitCode,
        kindsObserved = kindsSeen.ToArray(),
        childExitCode,
        outputSample = outputText.ToString(),
    }));

    int[] required = [17, 19, 18]; // started, mode-snapshot (before/after), child-exit
    var missing = required.Where(k => !kindsSeen.Contains(k)).ToArray();
    if (missing.Length > 0)
        return ("failed", "JIT", "native", $"{binPath} ran but never emitted envelope kind(s) {string.Join(',', missing)}; observed {string.Join(',', kindsSeen)}");
    if (childExitCode != 0)
        return ("failed", "JIT", "native", $"child exited {childExitCode}, expected 0 from '{probe[^1]}'");
    if (!outputText.ToString().Contains("native-fixture-probe", StringComparison.Ordinal))
        return ("failed", "JIT", "native", $"child's stdout never reached the launcher's output channel through the pseudo-terminal; got: {outputText}");
    if (runExitCode != 0)
        return ("failed", "JIT", "native", $"launcher process itself exited {runExitCode?.ToString() ?? "(timed out / killed)"}; expected a clean 0 teardown");
    return ("passed", "JIT", "native",
        $"{binPath}: real {(windows ? "ConPTY" : "PTY")} session observed against {sourcePath} (kinds {string.Join(',', kindsSeen)}, child-exit={childExitCode}, launcher exit 0)");
}

static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, int count)
{
    var offset = 0;
    while (offset < count)
    {
        var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset));
        if (read == 0) return false;
        offset += read;
    }
    return true;
}

(string status, string executionMode, string backend, string details) CheckPackages(string? packages)
{
    var dir = packages ?? "artifacts/packages/Release";
    if (!Directory.Exists(dir)) return ("failed", "JIT", "managed", $"{dir} does not exist");
    var nupkgs = Directory.GetFiles(dir, "*.nupkg");
    return nupkgs.Length > 0
        ? ("passed", "JIT", "managed", $"{nupkgs.Length} package(s) found in {dir}")
        : ("failed", "JIT", "managed", $"{dir} exists but contains no .nupkg files");
}

(string status, string executionMode, string backend, string details) CheckCoverage(string targetRid)
{
    var manifestPath = GetOption("--manifest") ?? "eng/coverage-manifest.json";
    if (!File.Exists(manifestPath)) return ("failed", "JIT", "managed", $"{manifestPath} not found");
    using var manifestDoc = JsonDocument.Parse(File.ReadAllText(manifestPath));
    var minLine = double.TryParse(GetOption("--min-line"), CultureInfo.InvariantCulture, out var ml) ? ml : manifestDoc.RootElement.GetProperty("minimumLine").GetDouble();
    var minBranch = double.TryParse(GetOption("--min-branch"), CultureInfo.InvariantCulture, out var mb) ? mb : manifestDoc.RootElement.GetProperty("minimumBranch").GetDouble();
    var merge = MergeCoverage(targetRid, manifestDoc.RootElement);
    if (merge.Totals is not { } totals) return (merge.Status!, "JIT", "managed", merge.Details!);
    var shortfalls = new List<string>();
    if (totals.LinePercent < minLine) shortfalls.Add($"line {totals.LinePercent:F1}% < required {minLine}%");
    if (totals.BranchPercent < minBranch) shortfalls.Add($"branch {totals.BranchPercent:F1}% < required {minBranch}%");
    return shortfalls.Count == 0
        ? ("passed", "JIT", "managed", $"{totals.Describe()} met {minLine}%/{minBranch}% line/branch thresholds")
        : ("failed", "JIT", "managed", $"{totals.Describe()}: {string.Join("; ", shortfalls)}");
}

// A no-regression gate for pull requests: merged coverage must not fall below the checked-in baseline.
// It never substitutes for `coverage`, whose manifest thresholds remain the release gate.
(string status, string executionMode, string backend, string details) CheckCoverageRatchet(string targetRid)
{
    var manifestPath = GetOption("--manifest") ?? "eng/coverage-manifest.json";
    var baselinePath = GetOption("--baseline") ?? "eng/coverage-baseline.json";
    if (!File.Exists(manifestPath)) return ("failed", "JIT", "managed", $"{manifestPath} not found");
    if (!File.Exists(baselinePath)) return ("failed", "JIT", "managed", $"{baselinePath} not found");
    using var manifestDoc = JsonDocument.Parse(File.ReadAllText(manifestPath));
    using var baselineDoc = JsonDocument.Parse(File.ReadAllText(baselinePath));
    var baseLine = baselineDoc.RootElement.GetProperty("line").GetDouble();
    var baseBranch = baselineDoc.RootElement.GetProperty("branch").GetDouble();
    var merge = MergeCoverage(targetRid, manifestDoc.RootElement);
    if (merge.Totals is not { } totals) return (merge.Status!, "JIT", "managed", merge.Details!);
    // Compared at the baseline's one-decimal precision, so unrelated churn cannot fail a pull request.
    var line = Math.Round(totals.LinePercent, 1);
    var branch = Math.Round(totals.BranchPercent, 1);
    var drops = new List<string>();
    if (line < baseLine) drops.Add($"line {line:F1}% < baseline {baseLine:F1}%");
    if (branch < baseBranch) drops.Add($"branch {branch:F1}% < baseline {baseBranch:F1}%");
    return drops.Count == 0
        ? ("passed", "JIT", "managed", $"{totals.Describe()}; no regression against {baselinePath} ({baseLine:F1}%/{baseBranch:F1}%)")
        : ("failed", "JIT", "managed", $"{totals.Describe()}: {string.Join("; ", drops)}");
}

// Merges every cobertura report under <input>/<rid> into one union: a source line is
// covered when any report hit it, and a branch point counts its best covered/valid condition pair. Duplicate
// report copies therefore add nothing. Only the manifest's assemblies count; generated interop declarations
// and literal data rows are excluded only when the manifest says so; an expected assembly missing from every
// report, or a source that cannot be read to classify its rows, fails rather than shrinking the denominator.
CoverageMerge MergeCoverage(string targetRid, JsonElement manifest)
{
    var inputRoot = GetOption("--input") ?? "artifacts/test-results";
    var reportDir = Path.Combine(inputRoot, targetRid);
    var reports = Directory.Exists(reportDir) ? Directory.GetFiles(reportDir, "*.cobertura.xml", SearchOption.AllDirectories) : [];
    if (reports.Length == 0) return new(null, "unprovisioned", $"no cobertura reports under {reportDir}; run the managed test suite with --coverage first");

    var assemblies = manifest.GetProperty("assemblies").EnumerateArray().Select(e => e.GetString()!).ToHashSet(StringComparer.Ordinal);
    var excludeInterop = manifest.TryGetProperty("excludeGeneratedInterop", out var interopFlag) && interopFlag.GetBoolean();
    var excludeLiteral = manifest.TryGetProperty("excludeLiteralData", out var literalFlag) && literalFlag.GetBoolean();
    var literalRow = new Regex("""^\s*(?:(?:0[xX][0-9A-Fa-f_]+[uUlL]*|\d[\d_]*(?:\.\d+)?[uUlLfFdDmM]*|'(?:\\.|[^'\\])+'|"(?:\\.|[^"\\])*"|[-+]|[\[\]{}(),;])\s*)+$""", RegexOptions.CultureInvariant);
    var literalToken = new Regex(@"0[xX][0-9A-Fa-f_]+|\d[\d_]*(?:\.\d+)?|'(?:\\.|[^'\\])+'|""(?:\\.|[^""\\])*""", RegexOptions.CultureInvariant);
    var condition = new Regex(@"\((\d+)/(\d+)\)", RegexOptions.CultureInvariant);

    var lines = new Dictionary<(string File, int Line), (bool Hit, int BranchCovered, int BranchValid)>();
    var excluded = new HashSet<(string File, int Line)>();
    var seen = new HashSet<string>(StringComparer.Ordinal);
    var sources = new Dictionary<string, string[]?>(StringComparer.Ordinal);

    foreach (var report in reports)
    {
        var root = XDocument.Load(report).Root;
        if (root is null) return new(null, "failed", $"{report} has no root element");
        foreach (var package in root.Descendants("package"))
        {
            var name = package.Attribute("name")?.Value;
            if (name is null || !assemblies.Contains(name)) continue;
            seen.Add(name);
            foreach (var cls in package.Descendants("class"))
            {
                var file = cls.Attribute("filename")?.Value;
                if (string.IsNullOrEmpty(file)) return new(null, "failed", $"{report}: a class in {name} has no source filename");
                var generatedInterop = excludeInterop && file.Replace('\\', '/').Contains("/Microsoft.Interop.", StringComparison.Ordinal) && file.EndsWith(".g.cs", StringComparison.Ordinal);
                // Only the class's own line table: <methods> repeats the same lines.
                foreach (var line in cls.Element("lines")?.Elements("line") ?? [])
                {
                    var key = (file, int.Parse(line.Attribute("number")!.Value, CultureInfo.InvariantCulture));
                    if (generatedInterop) { excluded.Add(key); continue; }
                    if (excludeLiteral)
                    {
                        if (!sources.TryGetValue(file, out var text)) sources[file] = text = File.Exists(file) ? File.ReadAllLines(file) : null;
                        if (text is null) return new(null, "failed", $"{report}: cannot read {file} to classify literal data rows; run coverage on the host that produced the report");
                        var source = key.Item2 >= 1 && key.Item2 <= text.Length ? text[key.Item2 - 1] : "";
                        // A table data row: only literals, at least two of them, continuing an initializer. A lone
                        // literal (e.g. one argument of a call spread over lines) is code and stays counted.
                        if (literalRow.IsMatch(source) && source.TrimEnd().EndsWith(',') && literalToken.Matches(source).Count >= 2) { excluded.Add(key); continue; }
                    }
                    var hit = long.Parse(line.Attribute("hits")?.Value ?? "0", CultureInfo.InvariantCulture) > 0;
                    int covered = 0, valid = 0;
                    if (condition.Match(line.Attribute("condition-coverage")?.Value ?? "") is { Success: true } m)
                    {
                        covered = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                        valid = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    }
                    lines[key] = lines.TryGetValue(key, out var prior)
                        ? (prior.Hit || hit, Math.Max(prior.BranchCovered, covered), Math.Max(prior.BranchValid, valid))
                        : (hit, covered, valid);
                }
            }
        }
    }

    var missing = assemblies.Where(a => !seen.Contains(a)).Order(StringComparer.Ordinal).ToList();
    if (missing.Count > 0) return new(null, "failed", $"expected assemblies absent from every report under {reportDir}: {string.Join(", ", missing)}");
    if (lines.Count == 0) return new(null, "failed", $"reports under {reportDir} contain no coverable lines for {string.Join(", ", assemblies)}");

    var totals = new CoverageTotals(reports.Length, reportDir,
        lines.Values.Count(l => l.Hit), lines.Count,
        lines.Values.Sum(l => Math.Min(l.BranchCovered, l.BranchValid)), lines.Values.Sum(l => l.BranchValid),
        excluded.Count);
    return new(totals, null, null);
}

(string status, string executionMode, string backend, string details) CheckPerf(string targetRid)
{
    var refPath = GetOption("--reference-manifest") ?? "eng/perf-reference.json";
    var perfPath = Path.Combine("artifacts", "perf-results", targetRid + ".json");
    if (!File.Exists(perfPath)) return ("unprovisioned", "JIT", "managed", $"no benchmark results at {perfPath}; the benchmark suite has not been run on this host");
    if (!File.Exists(refPath)) return ("failed", "JIT", "managed", $"{refPath} not found");
    using var refDoc = JsonDocument.Parse(File.ReadAllText(refPath));
    using var resultDoc = JsonDocument.Parse(File.ReadAllText(perfPath));
    var thresholds = refDoc.RootElement.GetProperty("thresholds");
    var hasMeasurements = resultDoc.RootElement.TryGetProperty("measurements", out var measured);
    var failures = new List<string>();
    foreach (var t in thresholds.EnumerateObject())
    {
        if (!hasMeasurements || !measured.TryGetProperty(t.Name, out var actual)) { failures.Add($"missing measurement '{t.Name}'"); continue; }
        var limit = t.Value.GetDouble();
        var value = actual.GetDouble();
        if (value > limit) failures.Add($"{t.Name}: {value} > threshold {limit}");
    }
    return failures.Count == 0
        ? ("passed", "JIT", "managed", $"{perfPath} met all thresholds from {refPath}")
        : ("failed", "JIT", "managed", string.Join("; ", failures));
}
(string status, string executionMode, string backend, string details) CheckAot(string targetRid)
{
    var dir = Path.Combine("artifacts", "aot", targetRid);
    var hostOverride = GetOption("--host");
    // Windows executables carry .exe; accept the extensionless path native.yml passes on every lane.
    if (hostOverride is not null && !File.Exists(hostOverride) && File.Exists(hostOverride + ".exe")) hostOverride += ".exe";
    if (!Directory.Exists(dir)) return ("unprovisioned", "JIT", "managed", $"{dir} not found; publish tests/DotTui.TestHost with PublishAot=true for {targetRid}");
    var ignoredExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".pdb", ".dbg", ".xml", ".json", ".dll", ".dsym" };
    var candidates = hostOverride is not null ? [hostOverride] : Directory.GetFiles(dir).Where(f => !ignoredExtensions.Contains(Path.GetExtension(f))).ToArray();
    if (candidates.Length == 0 || (hostOverride is not null && !File.Exists(hostOverride)))
        return ("unprovisioned", "JIT", "managed", $"{(hostOverride ?? dir)} contains no candidate binary (only debug/metadata files)");
    var head = new byte[4];
    foreach (var candidate in candidates)
    {
        Array.Clear(head);
        using (var fs = File.OpenRead(candidate))
        {
            var read = fs.Read(head);
            if (read < 4) continue;
        }
        var format = head switch
        {
            [0x7F, (byte)'E', (byte)'L', (byte)'F'] => "ELF",
            [(byte)'M', (byte)'Z', _, _] => "PE",
            [0xCF, 0xFA, 0xED, 0xFE] or [0xCE, 0xFA, 0xED, 0xFE] or [0xFE, 0xED, 0xFA, 0xCF] or [0xFE, 0xED, 0xFA, 0xCE] => "Mach-O",
            [0xCA, 0xFE, 0xBA, 0xBE] => "Mach-O universal",
            _ => null,
        };
        if (format is null) continue;
        // A framework-dependent (JIT) publish also ships a native apphost in the same format, so the header
        // alone proves nothing: JIT output always carries the managed entry assembly and its runtimeconfig.
        // Strip only a real ".exe": for "DotTui.TestHost", GetFileNameWithoutExtension would drop ".TestHost".
        var stem = candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? candidate[..^4] : candidate;
        var jitMarkers = new[] { stem + ".dll", stem + ".runtimeconfig.json" }.Where(File.Exists).ToArray();
        if (jitMarkers.Length > 0)
            return ("failed", "JIT", "managed", $"{candidate} is a {format} apphost for JIT output ({string.Join(", ", jitMarkers.Select(Path.GetFileName))} beside it), not a native AOT binary");
        return ("passed", "AOT", "native", $"{candidate} is a native AOT {format} binary with no managed entry assembly or runtimeconfig beside it");
    }
    return ("failed", "JIT", "managed", $"{dir} contains files but none are native ELF/PE/Mach-O binaries; publish produced JIT output only");
}

(string status, string executionMode, string backend, string details) CheckConsumers()
{
    var root = GetOption("--output") ?? Path.Combine("artifacts", "package-consumers");
    if (!Directory.Exists(root)) return ("failed", "JIT", "managed", $"{root} does not exist; add throwaway console projects that reference the packed NuGet feed");
    var dirs = Directory.GetDirectories(root);
    if (dirs.Length == 0) return ("failed", "JIT", "managed", $"{root} exists but has no consumer project directories");
    var missing = dirs.Where(d => Directory.GetFiles(d, "*build*.log", SearchOption.AllDirectories).Length == 0).Select(Path.GetFileName).ToArray();
    return missing.Length == 0
        ? ("passed", "JIT", "managed", $"{dirs.Length} package consumer(s) have successful build-log evidence")
        : ("failed", "JIT", "managed", $"missing build-log evidence for: {string.Join(", ", missing)}");
}

// Terminals manifest: array of {name, executable, version, adapter, launchArguments, environment}.
// A row is confirmed present only when its executable actually resolves on this host.
(string status, string executionMode, string backend, string details) CheckTerminalManifest(string? manifestPath)
{
    if (string.IsNullOrEmpty(manifestPath)) return ("unprovisioned", "JIT", "managed", "no --manifest/$DOTTUI_TEST_TERMINALS supplied; terminal emulator presence cannot be confirmed on this host");
    if (!File.Exists(manifestPath)) return ("unprovisioned", "JIT", "managed", $"{manifestPath} not found; terminal emulator presence cannot be confirmed on this host");
    using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
    if (!doc.RootElement.TryGetProperty("schemaVersion", out _) || !doc.RootElement.TryGetProperty("terminals", out var terminals) || terminals.ValueKind != JsonValueKind.Array)
        return ("failed", "JIT", "managed", $"{manifestPath} does not match the terminals manifest schema");
    var missing = new List<string>();
    var count = 0;
    foreach (var t in terminals.EnumerateArray())
    {
        count++;
        var name = t.GetProperty("name").GetString() ?? "(unnamed)";
        var executable = t.GetProperty("executable").GetString();
        if (executable is null || !ResolvesOnPath(executable)) missing.Add(name);
    }
    if (count == 0) return ("unprovisioned", "JIT", "managed", $"{manifestPath} declares zero terminals");
    return missing.Count == 0
        ? ("passed", "JIT", "managed", $"{count} terminal emulator(s) from {manifestPath} resolved on this host")
        : ("unprovisioned", "JIT", "managed", $"terminal executable(s) not found on this host: {string.Join(", ", missing)}");
}

// Audio devices manifest: array of {name, backend, playbackDeviceId, captureDeviceId, sampleRate, channelMap}.
// Cross-checked against `aplay -l`/`arecord -l` enumeration; unprovisioned if ALSA tooling itself is absent.
(string status, string executionMode, string backend, string details) CheckAudioManifest(string? manifestPath)
{
    if (string.IsNullOrEmpty(manifestPath)) return ("unprovisioned", "JIT", "managed", "no --manifest/$DOTTUI_TEST_AUDIO supplied; audio device presence cannot be confirmed on this host");
    if (!File.Exists(manifestPath)) return ("unprovisioned", "JIT", "managed", $"{manifestPath} not found; audio device presence cannot be confirmed on this host");
    using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
    if (!doc.RootElement.TryGetProperty("schemaVersion", out _) || !doc.RootElement.TryGetProperty("audio", out var audio) || audio.ValueKind != JsonValueKind.Array)
        return ("failed", "JIT", "managed", $"{manifestPath} does not match the audio-devices manifest schema");
    var devices = audio.EnumerateArray().ToArray();
    if (devices.Length == 0) return ("unprovisioned", "JIT", "managed", $"{manifestPath} declares zero audio devices");
    var playback = ProbeAlsaOutput("aplay");
    var capture = ProbeAlsaOutput("arecord");
    if (playback is null && capture is null) return ("unprovisioned", "JIT", "managed", "aplay/arecord unavailable; cannot enumerate ALSA devices on this host");
    var missing = new List<string>();
    foreach (var d in devices)
    {
        var name = d.GetProperty("name").GetString() ?? "(unnamed)";
        var playbackId = d.TryGetProperty("playbackDeviceId", out var pb) ? pb.GetString() : null;
        var captureId = d.TryGetProperty("captureDeviceId", out var cp) ? cp.GetString() : null;
        var playbackOk = playbackId is null || (playback?.Contains(playbackId, StringComparison.OrdinalIgnoreCase) ?? false);
        var captureOk = captureId is null || (capture?.Contains(captureId, StringComparison.OrdinalIgnoreCase) ?? false);
        if (!playbackOk || !captureOk) missing.Add(name);
    }
    return missing.Count == 0
        ? ("passed", "JIT", "managed", $"{devices.Length} audio device(s) from {manifestPath} enumerated via ALSA on this host")
        : ("unprovisioned", "JIT", "managed", $"audio device(s) not enumerated by ALSA: {string.Join(", ", missing)}");
}

string? ProbeAlsaOutput(string exe)
{
    try
    {
        var psi = new ProcessStartInfo(exe);
        psi.ArgumentList.Add("-l");
        var run = RunToExit(psi, TimeSpan.FromSeconds(5));
        return run is { ExitCode: not null } ? run.StandardOutput : null;
    }
    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
    {
        return null;
    }
}

// Starts `psi`, drains stdout and stderr concurrently from the moment the child starts, and waits for
// exit. Reading neither pipe (or only one) lets a chatty child fill the OS pipe buffer and block on its
// own write forever, while this process blocks forever in WaitForExit: the classic redirected-Process
// deadlock. Returns null if the process could not be started; ExitCode is null if it was killed after
// `timeout` elapsed.
static ProcessRun? RunToExit(ProcessStartInfo psi, TimeSpan timeout)
{
    psi.UseShellExecute = false;
    psi.RedirectStandardOutput = true;
    psi.RedirectStandardError = true;
    using var p = Process.Start(psi);
    if (p is null) return null;
    var stdout = p.StandardOutput.ReadToEndAsync();
    var stderr = p.StandardError.ReadToEndAsync();
    var exited = p.WaitForExit(timeout);
    if (!exited)
    {
        try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
        p.WaitForExit();
    }
    return new ProcessRun(exited ? p.ExitCode : null, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
}

static string Tail(string text, int maxChars = 4000) => text.Length <= maxChars ? text : "..." + text[^maxChars..];
// Summarises the TestCategory=native-pty TRX that native.yml's filtered `dotnet test` step writes: passed only
// when at least one native-pty test passed and none failed; unprovisioned when there is no TRX or every result
// was skipped/inconclusive (no real PTY/ConPTY on this runner); failed otherwise.
(string status, string executionMode, string backend, string details) CheckNativePty(string? resultsDir)
{
    if (string.IsNullOrEmpty(resultsDir) || !Directory.Exists(resultsDir))
        return ("unprovisioned", "JIT", "native", $"no native-pty results directory ({(string.IsNullOrEmpty(resultsDir) ? "--results not supplied" : resultsDir)}); the native-pty test run produced no output");
    var trxPath = Directory.EnumerateFiles(resultsDir, "*.trx", SearchOption.AllDirectories).FirstOrDefault();
    if (trxPath is null) return ("unprovisioned", "JIT", "native", $"no TRX under {resultsDir}; the native-pty test run did not complete");
    var ns = (XNamespace)"http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
    var outcomes = XDocument.Load(trxPath).Descendants(ns + "UnitTestResult").Select(r => r.Attribute("outcome")?.Value ?? "Failed").ToList();
    var passed = outcomes.Count(o => o == "Passed");
    var failed = outcomes.Count(o => o is not ("Passed" or "NotExecuted" or "Inconclusive"));
    if (failed > 0) return ("failed", "JIT", "native", $"{failed} native-pty test(s) failed ({trxPath})");
    if (passed == 0) return ("unprovisioned", "JIT", "native", $"no native-pty test passed ({outcomes.Count} result(s), all skipped or inconclusive) in {trxPath}");
    return ("passed", "JIT", "native", $"{passed} native-pty test(s) passed ({trxPath})");
}

bool ResolvesOnPath(string executable)
{
    if (Path.IsPathRooted(executable)) return File.Exists(executable);
    var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
    return pathVar.Split(Path.PathSeparator).Any(dir => dir.Length > 0 && File.Exists(Path.Combine(dir, executable)));
}

(string status, string executionMode, string backend, string details) CheckTestPrerequisites()
{
    var withFfmpeg = Array.IndexOf(args, "--with-ffmpeg") >= 0;
    var missing = new List<string>();
    var compiler = FindNativeCompiler();
    if (compiler is null) missing.Add($"a C compiler ({string.Join(" or ", NativeCompilerCandidates())})");
    if (!OperatingSystem.IsWindows() && !File.Exists("/dev/ptmx")) missing.Add("/dev/ptmx (PTY support)");
    if (withFfmpeg && !ProbeExecutable("ffmpeg", "-version")) missing.Add("ffmpeg");
    return missing.Count == 0
        ? ("passed", "JIT", "managed", $"{compiler} and PTY support probed present" + (withFfmpeg ? "; ffmpeg probed present" : ""))
        : ("failed", "JIT", "managed", $"missing prerequisites: {string.Join(", ", missing)}");
}

// Windows images ship LLVM clang, which targets the host architecture; their MinGW gcc is not guaranteed to on win-arm64.
string[] NativeCompilerCandidates() => OperatingSystem.IsWindows() ? ["clang", "gcc", "cc"] : ["cc"];

string? FindNativeCompiler() => NativeCompilerCandidates().FirstOrDefault(c => ProbeExecutable(c, "--version"));

bool ProbeExecutable(string exe, string probeArg)
{
    try
    {
        var psi = new ProcessStartInfo(exe);
        psi.ArgumentList.Add(probeArg);
        // Generous because the first run of a tool on a cold machine is slow: on macOS `cc` is a shim that first resolves the toolchain.
        var run = RunToExit(psi, TimeSpan.FromSeconds(60));
        return run is { ExitCode: 0 };
    }
    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
    {
        return false;
    }
}

(string status, string executionMode, string backend, string details) RunAcceptance(string targetRid)
{
    var manifestPath = GetOption("--manifest") ?? "eng/acceptance-manifest.json";
    if (!File.Exists(manifestPath)) return ("failed", "JIT", "managed", $"{manifestPath} not found");
    using var manifestDoc = JsonDocument.Parse(File.ReadAllText(manifestPath));
    var dir = Path.Combine("artifacts", "acceptance", targetRid);
    Directory.CreateDirectory(dir);

    var (categoryOutcomes, harnessFailures) = RunTaggedAcceptanceTests(dir);

    var caseCount = 0;
    var passedCount = 0;
    var failedIds = new List<string>();
    var unprovisionedIds = new List<string>();
    foreach (var c in manifestDoc.RootElement.GetProperty("cases").EnumerateArray())
    {
        caseCount++;
        var id = c.GetProperty("id").GetString()!;
        var fixturePath = c.TryGetProperty("fixturePath", out var fp) ? fp.GetString() : null;
        var nativeCell = c.TryGetProperty("nativeEvidence", out var ne) ? ne.GetString() : null;
        string caseStatus;
        string caseDetails;
        if (nativeCell is not null)
        {
            caseStatus = "unprovisioned";
            caseDetails = $"evidence is every RID's native '{nativeCell}' cell; resolved at release by 'acceptance-release'";
        }
        else if (fixturePath is not null && !FixtureIsProvisioned(fixturePath))
        {
            caseStatus = "unprovisioned";
            caseDetails = $"required fixture {fixturePath} is absent or empty";
        }
        else if (categoryOutcomes.TryGetValue($"acceptance:{id}", out var outcome))
        {
            caseStatus = outcome.Failed == 0 ? "passed" : "failed";
            caseDetails = $"{outcome.Passed}/{outcome.Passed + outcome.Failed} linked test(s) passed";
        }
        else if (harnessFailures.Count > 0)
        {
            caseStatus = "failed";
            caseDetails = "no result for this case: the test harness failed (see acceptance.json details)";
        }
        else
        {
            caseStatus = "unprovisioned";
            caseDetails = "no test is tagged with this case's TestCategory yet";
        }

        if (caseStatus == "passed") passedCount++;
        else if (caseStatus == "failed") failedIds.Add(id);
        else unprovisionedIds.Add(id);

        var artifact = new { schemaVersion = 1, caseId = id, status = caseStatus, rid = targetRid, executionMode = "JIT", backend = "managed", details = caseDetails };
        File.WriteAllText(Path.Combine(dir, id + ".json"), JsonSerializer.Serialize(artifact));
    }

    var summary = $"{passedCount}/{caseCount} passed; failed=[{string.Join(",", failedIds)}]; unprovisioned=[{string.Join(",", unprovisionedIds)}]"
        + (harnessFailures.Count > 0 ? $"; harness=[{string.Join(" | ", harnessFailures)}]" : "");
    return failedIds.Count > 0 || harnessFailures.Count > 0
        ? ("failed", "JIT", "managed", summary)
        : unprovisionedIds.Count > 0 ? ("unprovisioned", "JIT", "managed", summary) : ("passed", "JIT", "managed", summary);
}

// Release-time acceptance, run by release.yml's aggregate job over the downloaded artifacts: every manifest
// row takes the managed lane's per-case verdict, except rows that name a nativeEvidence cell, which pass only
// when that cell passed on every RID eng/native-cells.json lists (failed if any RID failed, else unprovisioned).
(string status, string executionMode, string backend, string details) ReleaseAcceptance(string? managedDir, string? nativeDir)
{
    const string cellsPath = "eng/native-cells.json";
    var manifestPath = GetOption("--manifest") ?? "eng/acceptance-manifest.json";
    if (managedDir is null || !Directory.Exists(managedDir)) return ("failed", "JIT", "managed", $"managed per-case acceptance results not found (--managed {managedDir ?? "not supplied"})");
    if (nativeDir is null || !Directory.Exists(nativeDir)) return ("failed", "JIT", "managed", $"native evidence not found (--native-evidence {nativeDir ?? "not supplied"})");
    if (!File.Exists(manifestPath)) return ("failed", "JIT", "managed", $"{manifestPath} not found");
    if (!File.Exists(cellsPath)) return ("failed", "JIT", "managed", $"{cellsPath} not found");
    using var manifestDoc = JsonDocument.Parse(File.ReadAllText(manifestPath));
    using var cellsDoc = JsonDocument.Parse(File.ReadAllText(cellsPath));
    var rids = cellsDoc.RootElement.GetProperty("rids").EnumerateObject().Select(p => p.Name).ToArray();

    static string StatusIn(string path)
    {
        if (!File.Exists(path)) return "missing";
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("status").GetString() ?? "missing";
    }

    var caseCount = 0;
    var passedCount = 0;
    var failedIds = new List<string>();
    var unprovisionedIds = new List<string>();
    var nativeNotes = new List<string>();
    foreach (var c in manifestDoc.RootElement.GetProperty("cases").EnumerateArray())
    {
        caseCount++;
        var id = c.GetProperty("id").GetString()!;
        string caseStatus;
        if (c.TryGetProperty("nativeEvidence", out var ne) && ne.GetString() is { } nativeCell)
        {
            var perRid = rids.Select(r => (Rid: r, Status: StatusIn(Path.Combine(nativeDir, $"native-{r}", nativeCell + ".json")))).ToArray();
            var notPassed = perRid.Where(p => p.Status != "passed").ToArray();
            caseStatus = notPassed.Length == 0 ? "passed" : notPassed.Any(p => p.Status == "failed") ? "failed" : "unprovisioned";
            nativeNotes.Add(notPassed.Length == 0
                ? $"{id}: '{nativeCell}' passed on all {rids.Length} RIDs"
                : $"{id}: '{nativeCell}' not passed on {string.Join(", ", notPassed.Select(p => $"{p.Rid}={p.Status}"))}");
        }
        else
        {
            var managed = StatusIn(Path.Combine(managedDir, id + ".json"));
            caseStatus = managed is "passed" or "unprovisioned" ? managed : "failed";
        }

        if (caseStatus == "passed") passedCount++;
        else if (caseStatus == "failed") failedIds.Add(id);
        else unprovisionedIds.Add(id);
    }

    var summary = $"{passedCount}/{caseCount} passed; failed=[{string.Join(",", failedIds)}]; unprovisioned=[{string.Join(",", unprovisionedIds)}]; native: {string.Join("; ", nativeNotes)}";
    return failedIds.Count > 0
        ? ("failed", "JIT", "managed", summary)
        : unprovisionedIds.Count > 0 ? ("unprovisioned", "JIT", "managed", summary) : ("passed", "JIT", "managed", summary);
}

bool FixtureIsProvisioned(string fixturePath) =>
    Directory.Exists(fixturePath) && Directory.EnumerateFiles(fixturePath, "*", SearchOption.AllDirectories).Any(f => Path.GetFileName(f) != "provenance.txt");

// Runs every test tagged with an "acceptance:*" TestCategory once (across both test projects - most
// acceptance rows are pure managed-semantics tests in DotTui.UnitTests, but a few, like
// 'resource-cycles', need real OS resources only DotTui.IntegrationTests fixtures provide) and returns
// merged pass/fail counts per category.
(Dictionary<string, (int Passed, int Failed)> Outcomes, List<string> HarnessFailures) RunTaggedAcceptanceTests(string artifactDir)
{
    var outcomes = new Dictionary<string, (int Passed, int Failed)>();
    var harnessFailures = new List<string>();
    foreach (var project in new[] { "tests/DotTui.UnitTests/DotTui.UnitTests.csproj", "tests/DotTui.IntegrationTests/DotTui.IntegrationTests.csproj" })
    {
        var (projectOutcomes, harnessFailure) = RunTaggedAcceptanceProject(artifactDir, project);
        if (harnessFailure is not null) harnessFailures.Add(harnessFailure);
        foreach (var (category, outcome) in projectOutcomes)
        {
            var prev = outcomes.GetValueOrDefault(category);
            outcomes[category] = (prev.Passed + outcome.Passed, prev.Failed + outcome.Failed);
        }
    }
    return (outcomes, harnessFailures);
}

(Dictionary<string, (int Passed, int Failed)> Outcomes, string? HarnessFailure) RunTaggedAcceptanceProject(string artifactDir, string projectPath)
{
    var trxDir = Path.Combine(Path.GetFullPath(artifactDir), "trx", Path.GetFileNameWithoutExtension(projectPath));
    if (Directory.Exists(trxDir)) Directory.Delete(trxDir, recursive: true);
    Directory.CreateDirectory(trxDir);
    var psi = new ProcessStartInfo("dotnet");
    // MTP's TestCategory filter only supports an exact match on one full category string (verified: an
    // exact "TestCategory=acceptance:buffer-bounds" filter works; a prefix/contains form like
    // "TestCategory=acceptance" or "TestCategory=~acceptance" parses but matches nothing, since no test's
    // category is literally "acceptance" - every acceptance-manifest row is tagged "acceptance:<id>").
    // Running each whole project and filtering client-side below by category prefix is correct regardless
    // of what filter operators a given MTP version supports.
    // `--report-trx` is the Microsoft.Testing.Platform-native flag (the legacy VSTest `--logger
    // "trx;LogFileName=..."` argument is not recognized by an MTP test host and silently yields "zero
    // tests ran" instead of an error); its output filename is host-computed, not caller-specified, so the
    // result is located afterward by globbing `--results-directory` for the single `*.trx` it writes.
    foreach (var a in new[] { "test", projectPath, "-c", "Release", "--report-trx", "--results-directory", trxDir }) psi.ArgumentList.Add(a);
    var outcomes = new Dictionary<string, (int Passed, int Failed)>();
    var run = RunToExit(psi, TimeSpan.FromMinutes(60));
    if (run is null) return (outcomes, $"{projectPath}: 'dotnet' could not be started");
    if (run.ExitCode is null) return (outcomes, $"{projectPath}: 'dotnet test' did not exit within 60 minutes and was killed; output tail: {Tail(run.Combined)}");
    var trxPath = Directory.Exists(trxDir) ? Directory.EnumerateFiles(trxDir, "*.trx").FirstOrDefault() : null;
    if (trxPath is null) return (outcomes, $"{projectPath}: 'dotnet test' exited {run.ExitCode} without writing a TRX report; output tail: {Tail(run.Combined)}");

    var ns = (XNamespace)"http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
    var trx = XDocument.Load(trxPath);
    var categoriesByTestId = trx.Descendants(ns + "UnitTest")
        .ToDictionary(
            u => u.Attribute("id")!.Value,
            u => u.Element(ns + "TestCategory")?.Elements(ns + "TestCategoryItem").Select(i => i.Attribute("TestCategory")!.Value).ToArray() ?? []);
    var anyFailedResult = false;
    foreach (var r in trx.Descendants(ns + "UnitTestResult"))
    {
        var outcome = r.Attribute("outcome")?.Value ?? "Failed";
        if (outcome is "NotExecuted" or "Inconclusive") continue;
        var passed = outcome is "Passed";
        if (!passed) anyFailedResult = true;
        var testId = r.Attribute("testId")?.Value;
        if (testId is null || !categoriesByTestId.TryGetValue(testId, out var categories)) continue;
        foreach (var category in categories.Where(c => c.StartsWith("acceptance:", StringComparison.Ordinal)))
        {
            var prev = outcomes.GetValueOrDefault(category);
            outcomes[category] = passed ? (prev.Passed + 1, prev.Failed) : (prev.Passed, prev.Failed + 1);
        }
    }
    if (run.ExitCode != 0 && !anyFailedResult)
        return (outcomes, $"{projectPath}: 'dotnet test' exited {run.ExitCode} but its TRX records no failed test; output tail: {Tail(run.Combined)}");
    return (outcomes, null);
}

sealed record CoverageTotals(int Reports, string ReportDir, int LinesCovered, int LinesValid, int BranchesCovered, int BranchesValid, int ExcludedLines)
{
    public double LinePercent => LinesValid == 0 ? 0 : 100.0 * LinesCovered / LinesValid;
    public double BranchPercent => BranchesValid == 0 ? 100 : 100.0 * BranchesCovered / BranchesValid;
    public string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"{Reports} report(s) under {ReportDir} merged: line {LinePercent:F1}% ({LinesCovered}/{LinesValid}), branch {BranchPercent:F1}% ({BranchesCovered}/{BranchesValid}); {ExcludedLines} generated-interop/literal-data line(s) excluded");
}
sealed record CoverageMerge(CoverageTotals? Totals, string? Status, string? Details);
sealed record VerifyResult(int schemaVersion, string command, string status, string rid, string executionMode, string backend, string manifestHash, string details);
sealed record ProcessRun(int? ExitCode, string StandardOutput, string StandardError)
{
    public string Combined => StandardOutput + StandardError;
}
