using System.ComponentModel;
using Jc.Visual.Core;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SkiaSharp;

namespace Jc.Visual.Cli;

public sealed record ResultPage<T>(IReadOnlyList<T> Items, int Total, int? NextOffset);
public sealed record TargetInfo(string Name, string? Description, int TimeoutSeconds);
public sealed record TargetList(IReadOnlyList<TargetInfo> Targets);
public sealed record ProjectList(IReadOnlyList<Project> Projects);
public sealed record SnapshotResult(string Key, ComparisonResult Comparison);
public sealed record RunDetails(RunSummary Summary, string? SourceRevision, string? SourceBranch, ResultPage<SnapshotResult> Results);
public sealed record BaselineEntry(string Key, Snapshot Snapshot);
public sealed record BaselineDetails(string Channel, string? Revision, string? Parent, string? Actor, string? Reason,
    DateTimeOffset? ApprovedAt, string? SourceRun, ResultPage<BaselineEntry> Snapshots);

[McpServerToolType]
public sealed class McpTools(McpContext context, McpOperations operations)
{
    [McpServerTool(Name = "list_targets", ReadOnly = true, UseStructuredContent = true), Description("List named visual test targets configured by the server owner.")]
    public TargetList ListTargets() => new(context.Targets.Select(t => new TargetInfo(t.Name, t.Description, t.TimeoutSeconds)).ToArray());

    [McpServerTool(Name = "list_projects", ReadOnly = true, UseStructuredContent = true), Description("List registered projects in the configured visual store.")]
    public Task<ProjectList> ListProjects(CancellationToken ct) => Guard(async () => new ProjectList(await context.Store.ListProjectsAsync(ct)));

    [McpServerTool(Name = "list_runs", ReadOnly = true, UseStructuredContent = true), Description("List visual run summaries, newest first. Project defaults to the configured project.")]
    public Task<ResultPage<RunSummary>> ListRuns(string? projectId = null, int offset = 0, int limit = 50, CancellationToken ct = default) => Guard(async () =>
    {
        ValidatePage(offset, limit);
        var runs = await context.Store.ListRunsAsync(await ProjectAsync(projectId, ct), ct);
        return Page(runs.Select(RunSummary.From).ToArray(), offset, limit);
    });

    [McpServerTool(Name = "get_run", ReadOnly = true, UseStructuredContent = true), Description("Inspect run metadata and paginated snapshots, including snapshot keys, policies, bounds, and artifact hashes. Status: matched, changed, new, or error.")]
    public Task<RunDetails> GetRun(string runId, string? projectId = null, string? status = null,
        int offset = 0, int limit = 50, CancellationToken ct = default) => Guard(async () =>
    {
        ValidatePage(offset, limit);
        VisualStatus? filter = null;
        if (status is not null)
        {
            if (!Enum.TryParse<VisualStatus>(status, true, out var parsed) || !Enum.IsDefined(parsed))
                throw new InvalidDataException("Status must be matched, changed, new, or error.");
            filter = parsed;
        }
        var run = await context.Store.GetRunAsync(await ProjectAsync(projectId, ct), runId, ct);
        var items = run.Results.Where(r => filter is null || r.Status == filter).Select(r => new SnapshotResult(r.Snapshot.Key, r)).ToArray();
        return new RunDetails(RunSummary.From(run), run.SourceRevision, run.SourceBranch, Page(items, offset, limit));
    });

    [McpServerTool(Name = "get_baseline", ReadOnly = true, UseStructuredContent = true), Description("Inspect a channel's baseline revision and paginated snapshots. A missing channel has an empty baseline.")]
    public Task<BaselineDetails> GetBaseline(string? channel = null, string? projectId = null, int offset = 0,
        int limit = 50, CancellationToken ct = default) => Guard(async () =>
    {
        ValidatePage(offset, limit);
        channel ??= context.Config.Channel;
        var baseline = await context.Store.GetBaselineAsync(await ProjectAsync(projectId, ct), channel, ct);
        var items = baseline?.Snapshots.OrderBy(p => p.Key).Select(p => new BaselineEntry(p.Key, p.Value)).ToArray() ?? [];
        return new BaselineDetails(channel, baseline?.Id, baseline?.Parent, baseline?.Actor, baseline?.Reason,
            baseline?.ApprovedAt, baseline?.SourceRun, Page(items, offset, limit));
    });

    [McpServerTool(Name = "get_snapshot_image", ReadOnly = true), Description("View one candidate, baseline, or diff PNG belonging to a run's snapshot key. Previews fit within 1600 pixels; stored originals are unchanged.")]
    public Task<CallToolResult> GetSnapshotImage(string runId, string snapshotKey, string kind = "candidate",
        string? projectId = null, CancellationToken ct = default) => Guard(async () =>
    {
        var project = await ProjectAsync(projectId, ct);
        var run = await context.Store.GetRunAsync(project, runId, ct);
        var result = run.Results.SingleOrDefault(r => r.Snapshot.Key == snapshotKey)
            ?? throw new InvalidDataException("Unknown snapshot key for this run.");
        var hash = kind switch
        {
            "candidate" => result.Snapshot.Artifact,
            "baseline" => result.BaselineArtifact,
            "diff" => result.DiffArtifact,
            _ => throw new InvalidDataException("Image kind must be candidate, baseline, or diff.")
        } ?? throw new InvalidDataException("This snapshot has no " + kind + " image.");
        var bytes = await context.Store.GetArtifactAsync(project, hash, ct);
        using var bitmap = ImageComparer.Decode(bytes);
        var scale = Math.Min(1d, 1600d / Math.Max(bitmap.Width, bitmap.Height));
        int width = Math.Max(1, (int)Math.Round(bitmap.Width * scale)), height = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        if (scale < 1)
        {
            using var resized = bitmap.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul), SKFilterQuality.High)
                ?? throw new InvalidDataException("Cannot resize preview.");
            using var png = resized.Encode(SKEncodedImageFormat.Png, 100);
            bytes = png.ToArray();
        }
        if (((bytes.Length + 2L) / 3) * 4 > 4 * 1024 * 1024)
            throw new InvalidDataException("Preview exceeds the 4 MiB MCP limit. Inspect the original with jcv review.");
        return new CallToolResult
        {
            Content = [
                new TextContentBlock { Text = $"{kind}: {result.Snapshot.Id}; key={snapshotKey}; original={bitmap.Width}x{bitmap.Height}; preview={width}x{height}; artifact={hash}" },
                ImageContentBlock.FromBytes(bytes, "image/png")
            ]
        };
    });

    [McpServerTool(Name = "start_run", UseStructuredContent = true, Destructive = false), Description("Start a configured visual test target. Returns immediately; poll get_operation. Only one target runs at a time. Does not approve baselines.")]
    public Task<OperationView> StartRun(string target, string? channel = null, string? sourceRevision = null,
        string? sourceBranch = null, CancellationToken ct = default) => Guard(() => operations.StartAsync(target, channel, sourceRevision, sourceBranch, ct));

    [McpServerTool(Name = "get_operation", ReadOnly = true, UseStructuredContent = true), Description("Poll an operation in this server session. Returns state, bounded stdout/stderr tails, and final run summary. A completed execution may contain visual failures.")]
    public OperationView GetOperation(string operationId) => Guard(() => operations.Get(operationId));

    [McpServerTool(Name = "cancel_operation", UseStructuredContent = true), Description("Cancel a test operation and its child process tree. Poll until finalization finishes; partial captures are retained as an error run.")]
    public OperationView CancelOperation(string operationId) => Guard(() => operations.Cancel(operationId));

    [McpServerTool(Name = "ingest_bundle", UseStructuredContent = true, Destructive = false), Description("Import a completed PNG/JSON bundle within the configured workspace. Compares against a pinned baseline and stores a new run; never approves.")]
    public Task<RunSummary> IngestBundle(string directory, string? channel = null, CancellationToken ct = default) => Guard(async () =>
    {
        var path = context.BundlePath(directory);
        var service = new RunService(context.Store);
        var start = await service.BeginAsync(context.Config.ProjectId, channel ?? context.Config.Channel, ct: ct);
        return RunSummary.From(await service.IngestAsync(start, path, ct: ct));
    });

    [McpServerTool(Name = "recompare_run", UseStructuredContent = true, Destructive = false), Description("Create a new run from stored candidates against the current channel baseline. Historical results and baseline revisions remain unchanged.")]
    public Task<RunSummary> RecompareRun(string runId, string? projectId = null, CancellationToken ct = default) => Guard(async () =>
        RunSummary.From(await new RunService(context.Store).RecompareAsync(await ProjectAsync(projectId, ct), runId, ct)));

    private async Task<string> ProjectAsync(string? project, CancellationToken ct)
    {
        project ??= context.Config.ProjectId;
        if (!(await context.Store.ListProjectsAsync(ct)).Any(p => p.Id == project)) throw new InvalidDataException("Unknown project.");
        return project;
    }
    private static void ValidatePage(int offset, int limit)
    {
        if (offset < 0 || limit is < 1 or > 200) throw new InvalidDataException("Offset must be nonnegative and limit must be 1–200.");
    }
    private static ResultPage<T> Page<T>(IReadOnlyList<T> values, int offset, int limit) => new(values.Skip(offset).Take(limit).ToArray(),
        values.Count, offset < values.Count && values.Count - offset > limit ? offset + limit : null);

    private static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException or UnauthorizedAccessException)
        { throw new McpException(ex.Message); }
    }
    private static async Task<T> Guard<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException or UnauthorizedAccessException)
        { throw new McpException(ex.Message); }
    }
}
