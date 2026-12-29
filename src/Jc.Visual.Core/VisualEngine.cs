namespace Jc.Visual.Core;

public sealed class VisualEngine(IVisualStore store)
{
    public async Task<RunStart> BeginAsync(string project, string channel, string? sourceRevision = null,
        string? sourceBranch = null, CancellationToken ct = default)
    {
        var baseline = await store.GetBaselineAsync(project, channel, ct);
        return new(Guid.NewGuid().ToString("N"), project, channel, baseline?.Id, DateTimeOffset.UtcNow, sourceRevision, sourceBranch);
    }
    public async Task<RunManifest> CompleteAsync(RunStart start, IEnumerable<Snapshot> snapshots,
        Func<string, CancellationToken, Task<byte[]>> readArtifact, int testExitCode = 0,
        string? executionError = null, CancellationToken ct = default)
    {
        var baseline = start.BaselineRevision is null ? null :
            await store.GetRevisionAsync(start.ProjectId, start.BaselineRevision, ct)
            ?? throw new InvalidDataException("Pinned baseline revision is missing.");
        var results = new List<ComparisonResult>();
        var seen = new HashSet<string>();
        foreach (var snapshot in snapshots)
        {
            if (!seen.Add(snapshot.Key)) throw new InvalidDataException($"Duplicate snapshot: {snapshot.Id}.");
            try
            {
                snapshot.Validate();
                var png = await readArtifact(snapshot.Artifact, ct);
                if (Snapshot.Hash(png) != snapshot.Artifact) throw new InvalidDataException("Candidate artifact hash mismatch.");
                using var bitmap = ImageComparer.Decode(png);
                if (bitmap.Width != snapshot.Width || bitmap.Height != snapshot.Height) throw new InvalidDataException("Candidate dimensions do not match the manifest.");
                await store.PutArtifactAsync(start.ProjectId, png, ct);
                if (baseline is null || !baseline.Snapshots.TryGetValue(snapshot.Key, out var approved))
                    results.Add(new(snapshot, VisualStatus.New));
                else if (approved.Artifact == snapshot.Artifact && approved.Width == snapshot.Width && approved.Height == snapshot.Height)
                    results.Add(new(snapshot, VisualStatus.Matched, approved.Artifact));
                else
                {
                    var comparison = ImageComparer.Compare(await store.GetArtifactAsync(start.ProjectId, approved.Artifact, ct), png, snapshot.Policy);
                    var diff = comparison.ChangedPixels > 0 ? await store.PutArtifactAsync(start.ProjectId, comparison.Diff, ct) : null;
                    results.Add(new(snapshot, comparison.Matched ? VisualStatus.Matched : VisualStatus.Changed,
                        approved.Artifact, diff, comparison.ChangedPixels, comparison.Ratio, comparison.Bounds));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                results.Add(new(snapshot, VisualStatus.Error, Error: ex.Message));
            }
        }
        if (results.Count == 0) executionError ??= "No snapshots captured. Check the test filter and capture configuration.";
        var run = new RunManifest(1, start.Id, start.ProjectId, start.Channel, start.BaselineRevision, start.StartedAt,
            start.SourceRevision, start.SourceBranch,
            testExitCode != 0 || executionError is not null || results.Any(r => r.Status == VisualStatus.Error) ? RunState.Error : RunState.Complete,
            testExitCode, results, executionError);
        await store.SaveRunAsync(run, ct);
        return run;
    }
    public async Task<BaselineRevision> ApproveAsync(string project, ApprovalRequest request, CancellationToken ct = default)
    {
        var run = await store.GetRunAsync(project, request.RunId, ct);
        if (run.State != RunState.Complete || run.TestExitCode != 0 || run.Results.Count == 0 || run.Results.Any(r => r.Status == VisualStatus.Error))
            throw new InvalidDataException("Only complete runs without errors can be approved.");
        if (run.BaselineRevision != request.ExpectedRevision) throw new RevisionConflictException("Approval must target the run's pinned baseline revision.");
        var current = await store.GetBaselineAsync(project, run.Channel, ct);
        if (current?.Id != request.ExpectedRevision) throw new RevisionConflictException("Baseline changed. Recompare this run before approving.");
        var keys = request.SnapshotKeys.ToHashSet();
        if (keys.Count == 0 || keys.Count != request.SnapshotKeys.Count) throw new InvalidDataException("Select distinct snapshots to approve.");
        var selected = run.Results.Where(r => keys.Contains(r.Snapshot.Key)).ToArray();
        if (selected.Length != keys.Count) throw new InvalidDataException("Selection contains unknown snapshot keys.");
        var entries = current?.Snapshots.ToDictionary(p => p.Key, p => p.Value) ?? [];
        foreach (var item in selected) entries[item.Snapshot.Key] = item.Snapshot;
        return await Commit(project, run.Channel, request.ExpectedRevision, entries, request.Actor, request.Reason, run.Id, ct);
    }
    public async Task<BaselineRevision> ForkAsync(string project, string source, string target, string actor, string reason, CancellationToken ct = default)
    {
        if (await store.GetBaselineAsync(project, target, ct) is not null) throw new RevisionConflictException("Target channel already exists.");
        var baseline = await store.GetBaselineAsync(project, source, ct) ?? throw new InvalidDataException("Source channel does not exist.");
        return await Commit(project, target, null, baseline.Snapshots, actor, reason + $" (forked from {source}@{baseline.Id})", null, ct);
    }
    public async Task<BaselineRevision> RemoveAsync(string project, string channel, string expectedRevision,
        IReadOnlyList<string> keys, string actor, string reason, CancellationToken ct = default)
    {
        var current = await store.GetBaselineAsync(project, channel, ct) ?? throw new InvalidDataException("Channel does not exist.");
        if (current.Id != expectedRevision) throw new RevisionConflictException("Baseline changed; reload before removing snapshots.");
        var entries = current.Snapshots.ToDictionary(p => p.Key, p => p.Value);
        if (keys.Count == 0 || keys.Any(k => !entries.Remove(k))) throw new InvalidDataException("Select existing, distinct snapshot keys.");
        return await Commit(project, channel, expectedRevision, entries, actor, reason, null, ct);
    }
    private async Task<BaselineRevision> Commit(string project, string channel, string? expected,
        IReadOnlyDictionary<string, Snapshot> snapshots, string actor, string reason, string? run, CancellationToken ct)
    {
        var revision = new BaselineRevision(1, Guid.NewGuid().ToString("N"), expected, actor, reason, DateTimeOffset.UtcNow, run, snapshots);
        await store.CommitBaselineAsync(project, channel, expected, revision, ct);
        return revision;
    }
}
