using System.Text;
using Jc.Visual.Core;

namespace Jc.Visual.Cli;

public sealed record RunSummary(string Id, string ProjectId, string Channel, string? BaselineRevision,
    DateTimeOffset StartedAt, RunState State, int TestExitCode, bool Passed, int Matched, int Changed, int New, int Errors,
    string? Error)
{
    public static RunSummary From(RunManifest run) => new(run.Id, run.ProjectId, run.Channel, run.BaselineRevision,
        run.StartedAt, run.State, run.TestExitCode, run.Passed,
        run.Results.Count(r => r.Status == VisualStatus.Matched), run.Results.Count(r => r.Status == VisualStatus.Changed),
        run.Results.Count(r => r.Status == VisualStatus.New), run.Results.Count(r => r.Status == VisualStatus.Error), run.Error);
}
public sealed record OperationView(string OperationId, string RunId, string Target, string State,
    double ElapsedSeconds, string StdoutTail, string StderrTail, RunSummary? Run, string? Error);

public sealed class McpOperations(McpContext context) : IAsyncDisposable
{
    private sealed class Operation(string target, RunStart start, int timeout)
    {
        public string Target { get; } = target;
        public RunStart Start { get; } = start;
        public DateTimeOffset? Finished { get; set; }
        public string State { get; set; } = "running";
        public string? Error { get; set; }
        public RunManifest? Run { get; set; }
        public CancellationTokenSource Cancel { get; } = new();
        public CancellationTokenSource Timeout { get; } = new(TimeSpan.FromSeconds(timeout));
        public Task Task { get; set; } = Task.CompletedTask;
    }
    private readonly object sync = new();
    private readonly Dictionary<string, Operation> operations = [];
    private bool busy;
    private bool stopping;
    private bool disposed;

    public async Task<OperationView> StartAsync(string target, string? channel, string? sourceRevision,
        string? sourceBranch, CancellationToken ct)
    {
        var selected = context.Targets.SingleOrDefault(t => t.Name == target)
            ?? throw new InvalidDataException("Unknown target. Use list_targets.");
        lock (sync)
        {
            if (busy || stopping) throw new InvalidDataException("Server is busy or stopping. Wait for the current operation or cancel it.");
            busy = true;
        }
        try
        {
            var start = await new RunService(context.Store).BeginAsync(context.Config.ProjectId,
                channel ?? context.Config.Channel, sourceRevision, sourceBranch, ct);
            var operation = new Operation(target, start, selected.TimeoutSeconds);
            lock (sync)
            {
                if (stopping) { operation.Cancel.Dispose(); operation.Timeout.Dispose(); throw new InvalidDataException("Server is stopping."); }
                operations.Add(start.Id, operation);
                operation.Task = Task.Run(() => ExecuteAsync(operation, selected), CancellationToken.None);
            }
            return new(start.Id, start.Id, target, "running", 0, "", "", null, null);
        }
        catch { lock (sync) busy = false; throw; }
    }

    private async Task ExecuteAsync(Operation operation, McpTarget target)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(operation.Cancel.Token, operation.Timeout.Token);
        RunManifest? run = null;
        string? error = null;
        try
        {
            run = await new RunService(context.Store).ExecuteAsync(operation.Start, context.Config,
                target.Executable, target.Arguments, target.WorkingDirectory, captureLogs: true, cancellation.Token);
        }
        catch (Exception ex) { error = ex.Message; }
        lock (sync)
        {
            operation.Run = run;
            operation.Error = error;
            operation.State = error is not null ? "failed" : operation.Cancel.IsCancellationRequested ? "cancelled" :
                operation.Timeout.IsCancellationRequested ? "timedOut" : "completed";
            operation.Finished = DateTimeOffset.UtcNow;
            operation.Timeout.CancelAfter(System.Threading.Timeout.Infinite);
            busy = false;
        }
    }

    public OperationView Get(string operationId)
    {
        OperationView view;
        string directory;
        lock (sync)
        {
            if (!operations.TryGetValue(operationId, out var operation)) throw new InvalidDataException("Unknown operation; operation IDs belong to this server session.");
            var target = context.Targets.Single(t => t.Name == operation.Target);
            directory = Path.Combine(target.WorkingDirectory, ".visual", "runs", operation.Start.Id);
            view = new(operation.Start.Id, operation.Start.Id, operation.Target, operation.State,
                ((operation.Finished ?? DateTimeOffset.UtcNow) - operation.Start.StartedAt).TotalSeconds, "", "",
                operation.Run is null ? null : RunSummary.From(operation.Run), operation.Error);
        }
        return view with { StdoutTail = Tail(Path.Combine(directory, "stdout.log")), StderrTail = Tail(Path.Combine(directory, "stderr.log")) };
    }

    public OperationView Cancel(string operationId)
    {
        lock (sync)
        {
            if (!operations.TryGetValue(operationId, out var operation)) throw new InvalidDataException("Unknown operation.");
            if (operation.Finished is null) operation.Cancel.Cancel();
        }
        return Get(operationId);
    }

    private static string Tail(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[(int)Math.Min(8192, stream.Length)];
            stream.Seek(-buffer.Length, SeekOrigin.End);
            var count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return Encoding.UTF8.GetString(buffer, 0, count);
        }
        catch (FileNotFoundException) { return ""; }
        catch (DirectoryNotFoundException) { return ""; }
    }

    public async ValueTask DisposeAsync()
    {
        Operation[] pending;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            stopping = true;
            pending = operations.Values.ToArray();
            foreach (var operation in pending) if (operation.Finished is null) operation.Cancel.Cancel();
        }
        await Task.WhenAll(pending.Select(o => o.Task)).WaitAsync(TimeSpan.FromSeconds(20));
        foreach (var operation in pending) { operation.Cancel.Dispose(); operation.Timeout.Dispose(); }
    }
}
