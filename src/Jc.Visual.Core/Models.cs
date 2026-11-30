using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jc.Visual.Core;

public static class VisualJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)
        ?? throw new InvalidDataException("Empty JSON document.");
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static void Schema(int version)
    {
        if (version != 1) throw new InvalidDataException($"Unsupported schema version {version}; expected 1.");
    }
}

public sealed record Project(string Id, string Name);
public sealed record ComparisonPolicy(int ChannelTolerance = 0, double MaxChangedPixelRatio = 0)
{
    public void Validate()
    {
        if (ChannelTolerance is < 0 or > 255 || !double.IsFinite(MaxChangedPixelRatio) || MaxChangedPixelRatio is < 0 or > 1)
            throw new InvalidDataException("Tolerance must be 0–255 and changed-pixel ratio 0–1.");
    }
}
public sealed record RenderEnvironment(string Os, string Architecture, string Profile)
{
    public static RenderEnvironment Current(string profile) => new(
        System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows) ? "windows" :
        System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX) ? "macos" : "linux",
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(), profile);
}
public sealed record SnapshotVariant(double Width, double Height, double Scale, string Theme, string Culture);
public sealed record Snapshot(string Id, string Suite, RenderEnvironment Environment, SnapshotVariant Variant,
    string Artifact, int Width, int Height, ComparisonPolicy Policy)
{
    // Hash the structured identity, never user-controlled paths or ambiguous delimiters.
    public string Key => Hash(Encoding.UTF8.GetBytes(VisualJson.Write(new { Id, Suite, Environment, Variant })));
    public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(Suite) ||
            string.IsNullOrWhiteSpace(Environment.Os) || string.IsNullOrWhiteSpace(Environment.Architecture) ||
            string.IsNullOrWhiteSpace(Environment.Profile) || string.IsNullOrWhiteSpace(Variant.Theme) ||
            string.IsNullOrWhiteSpace(Variant.Culture)) throw new InvalidDataException("Snapshot identity is incomplete.");
        if (!double.IsFinite(Variant.Width) || !double.IsFinite(Variant.Height) || !double.IsFinite(Variant.Scale) ||
            Variant.Width <= 0 || Variant.Height <= 0 || Variant.Scale <= 0 || Width <= 0 || Height <= 0)
            throw new InvalidDataException("Snapshot dimensions and scale must be positive finite values.");
        Policy.Validate();
    }
}
public enum VisualStatus { Matched, Changed, New, Error }
public enum RunState { Complete, Error }
public sealed record PixelBounds(int X, int Y, int Width, int Height);
public sealed record ComparisonResult(Snapshot Snapshot, VisualStatus Status, string? BaselineArtifact = null,
    string? DiffArtifact = null, long ChangedPixels = 0, double ChangedPixelRatio = 0,
    PixelBounds? Bounds = null, string? Error = null, string EngineVersion = "rgba-v1");
public sealed record RunManifest(int SchemaVersion, string Id, string ProjectId, string Channel,
    string? BaselineRevision, DateTimeOffset StartedAt, string? SourceRevision, string? SourceBranch,
    RunState State, int TestExitCode, IReadOnlyList<ComparisonResult> Results, string? Error = null)
{
    [JsonIgnore] public bool Passed => State == RunState.Complete && TestExitCode == 0 && Results.Count > 0 &&
        Results.All(r => r.Status == VisualStatus.Matched);
}
public sealed record BaselineRevision(int SchemaVersion, string Id, string? Parent, string Actor, string Reason,
    DateTimeOffset ApprovedAt, string? SourceRun, IReadOnlyDictionary<string, Snapshot> Snapshots);
public sealed record RunStart(string Id, string ProjectId, string Channel, string? BaselineRevision,
    DateTimeOffset StartedAt, string? SourceRevision = null, string? SourceBranch = null);
public sealed record ApprovalRequest(string RunId, string? ExpectedRevision, IReadOnlyList<string> SnapshotKeys,
    string Actor, string Reason);
public sealed record CaptureBundle(int SchemaVersion, IReadOnlyList<Snapshot> Snapshots);
public sealed record VisualConfig(int SchemaVersion, string ProjectId, string Name, string Store,
    string Channel = "main", string Suite = "visual", string RenderProfile = "default-v1",
    ComparisonPolicy? Policy = null);
public sealed class RevisionConflictException(string message) : Exception(message);

/// <summary>Immutable content and revisions; channel updates are compare-and-swap operations.</summary>
public interface IVisualStore
{
    Task RegisterProjectAsync(Project project, CancellationToken ct = default);
    Task<IReadOnlyList<Project>> ListProjectsAsync(CancellationToken ct = default);
    Task<string> PutArtifactAsync(string projectId, byte[] png, CancellationToken ct = default);
    Task<byte[]> GetArtifactAsync(string projectId, string hash, CancellationToken ct = default);
    Task SaveRunAsync(RunManifest run, CancellationToken ct = default);
    Task<RunManifest> GetRunAsync(string projectId, string runId, CancellationToken ct = default);
    Task<IReadOnlyList<RunManifest>> ListRunsAsync(string projectId, CancellationToken ct = default);
    Task<BaselineRevision?> GetBaselineAsync(string projectId, string channel, CancellationToken ct = default);
    Task<BaselineRevision?> GetRevisionAsync(string projectId, string revisionId, CancellationToken ct = default);
    Task CommitBaselineAsync(string projectId, string channel, string? expectedRevision,
        BaselineRevision revision, CancellationToken ct = default);
}
