namespace Jc.Visual.Core;

// Public HTTP DTOs deliberately carry captures, not client-asserted comparison results.
// The future service uses VisualEngine and IVisualStore for authoritative comparisons.
public sealed record CreateRunRequest(int SchemaVersion, string Channel, string? SourceRevision = null, string? SourceBranch = null);
public sealed record CompleteRunRequest(int SchemaVersion, IReadOnlyList<Snapshot> Snapshots, int TestExitCode = 0, string? ExecutionError = null);
public sealed record ForkChannelRequest(string Source, string Target, string Actor, string Reason);
public sealed record RemoveBaselinesRequest(string Channel, string ExpectedRevision, IReadOnlyList<string> SnapshotKeys, string Actor, string Reason);
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);
public sealed record ApiError(string Code, string Message, string? RequestId = null);
