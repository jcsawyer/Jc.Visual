using System.Diagnostics;
using Jc.Visual.Core;

namespace Jc.Visual.Cli;

/// <summary>Shared CLI/MCP execution; capture stays in the producer process.</summary>
public sealed class RunService(IVisualStore store)
{
    public async Task<RunStart> BeginAsync(string project, string channel, string? sourceRevision = null,
        string? sourceBranch = null, CancellationToken ct = default)
    {
        if (!(await store.ListProjectsAsync(ct)).Any(p => p.Id == project))
            throw new InvalidDataException("Project is not registered. Run 'jcv init'.");
        return await new VisualEngine(store).BeginAsync(project, channel, sourceRevision, sourceBranch, ct);
    }

    public async Task<RunManifest> IngestAsync(RunStart start, string bundle, int testExit = 0,
        string? error = null, CancellationToken ct = default)
    {
        var captured = await CaptureFiles.ReadAsync(bundle, ct);
        var errors = string.Join("\n", new[] { error, captured.Error }.Where(s => s is not null));
        return await new VisualEngine(store).CompleteAsync(start, captured.Snapshots,
            (hash, token) => CaptureFiles.ReadArtifactAsync(bundle, hash, token), testExit,
            errors.Length == 0 ? null : errors, ct);
    }

    public async Task<RunManifest> RecompareAsync(string project, string runId, CancellationToken ct = default)
    {
        var previous = await store.GetRunAsync(project, runId, ct);
        var start = await BeginAsync(project, previous.Channel, previous.SourceRevision, previous.SourceBranch, ct);
        return await new VisualEngine(store).CompleteAsync(start, previous.Results.Select(r => r.Snapshot),
            (hash, token) => store.GetArtifactAsync(project, hash, token), previous.TestExitCode, previous.Error, ct);
    }

    public async Task<RunManifest> ExecuteAsync(RunStart start, VisualConfig? config, string executable,
        IReadOnlyList<string> arguments, string workingDirectory, bool captureLogs = false,
        CancellationToken ct = default)
    {
        var directory = Path.Combine(workingDirectory, ".visual", "runs", start.Id);
        var bundle = Path.Combine(directory, "bundle");
        Directory.CreateDirectory(bundle);
        await File.WriteAllTextAsync(Path.Combine(directory, "start.json"), VisualJson.Write(start), ct);
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, WorkingDirectory = workingDirectory,
            RedirectStandardOutput = captureLogs, RedirectStandardError = captureLogs
        };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);
        psi.Environment["JCV_BUNDLE"] = bundle;
        psi.Environment["JCV_SUITE"] = config?.Suite ?? "visual";
        psi.Environment["JCV_RENDER_PROFILE"] = config?.RenderProfile ?? "default-v1";
        psi.Environment["JCV_POLICY"] = VisualJson.Write(config?.Policy ?? new());
        int exit = -1;
        string? error = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            using var process = Process.Start(psi) ?? throw new IOException("Could not start test process.");
            using var registration = ct.Register(() =>
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });
            using var drainCancellation = new CancellationTokenSource();
            var output = captureLogs ? DrainAsync(process.StandardOutput, Path.Combine(directory, "stdout.log"), drainCancellation.Token) : Task.CompletedTask;
            var errors = captureLogs ? DrainAsync(process.StandardError, Path.Combine(directory, "stderr.log"), drainCancellation.Token) : Task.CompletedTask;
            try
            {
                await process.WaitForExitAsync(ct);
                exit = process.ExitCode;
                if (exit != 0) error = $"Test process exited with code {exit}. Partial captures retained at {bundle}.";
            }
            finally
            {
                // Descendants may inherit the pipes; never let them hold finalization open indefinitely.
                try { await Task.WhenAll(output, errors).WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException)
                {
                    error ??= "Timed out draining test output.";
                    await drainCancellation.CancelAsync();
                    try { await Task.WhenAll(output, errors); }
                    catch (OperationCanceledException) { }
                }
            }
            if (ct.IsCancellationRequested) { exit = -1; error = "Test execution cancelled or timed out. Partial captures retained."; }
        }
        catch (Exception ex) { error = ex is OperationCanceledException ? "Test execution cancelled or timed out. Partial captures retained." : ex.Message; }

        // Finalize partial captures independently of the cancelled execution token.
        using var finalization = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await IngestAsync(start, bundle, exit, error, finalization.Token);
    }

    private static async Task DrainAsync(StreamReader reader, string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        await using var writer = new StreamWriter(stream) { AutoFlush = true };
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0) await writer.WriteAsync(buffer.AsMemory(0, count), ct);
    }
}
