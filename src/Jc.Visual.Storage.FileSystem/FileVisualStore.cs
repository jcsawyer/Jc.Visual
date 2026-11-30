using System.Text;
using System.Text.RegularExpressions;
using Jc.Visual.Core;

namespace Jc.Visual.Storage.FileSystem;

public sealed partial class FileVisualStore : IVisualStore
{
    public string Root { get; }
    public FileVisualStore(string root) => Root = Path.GetFullPath(root);
    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9._-]{0,127}$")] private static partial Regex SafeId();
    [GeneratedRegex("^[a-f0-9]{64}$")] private static partial Regex SafeHash();
    public static string Id(string value) => SafeId().IsMatch(value) ? value : throw new InvalidDataException("IDs must be 1–128 letters, numbers, dots, underscores or hyphens and start with a letter or number.");
    private string ProjectPath(string id) => Path.Combine(Root, "projects", Id(id));
    private string ArtifactPath(string id, string hash) => Path.Combine(ProjectPath(id), "artifacts",
        SafeHash().IsMatch(hash) ? hash + ".png" : throw new InvalidDataException("Invalid SHA-256 artifact hash."));
    private string ChannelPath(string project, string channel)
    {
        if (string.IsNullOrWhiteSpace(channel) || channel.Length > 256) throw new InvalidDataException("Channel must contain 1–256 characters.");
        return Path.Combine(ProjectPath(project), "channels", Snapshot.Hash(Encoding.UTF8.GetBytes(channel)) + ".json");
    }
    private static async Task<T> Read<T>(string path, CancellationToken ct) => VisualJson.Read<T>(await File.ReadAllTextAsync(path, ct));
    private static async Task AtomicWrite(string path, byte[] bytes, bool replace, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, ct);
                stream.Flush(true);
            }
            try { File.Move(temp, path, replace); }
            catch (IOException) when (!replace && File.Exists(path))
            {
                if (!(await File.ReadAllBytesAsync(path, ct)).AsSpan().SequenceEqual(bytes))
                    throw new InvalidDataException("An immutable record already exists with different content.");
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    private static Task Write<T>(string path, T value, bool replace, CancellationToken ct) =>
        AtomicWrite(path, Encoding.UTF8.GetBytes(VisualJson.Write(value)), replace, ct);
    private async Task RequireProject(string id, CancellationToken ct) =>
        _ = await Read<Project>(Path.Combine(ProjectPath(id), "project.json"), ct);

    public async Task RegisterProjectAsync(Project project, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(project.Name)) throw new InvalidDataException("Project name is required.");
        await Write(Path.Combine(ProjectPath(project.Id), "project.json"), project, false, ct);
    }
    public async Task<IReadOnlyList<Project>> ListProjectsAsync(CancellationToken ct = default)
    {
        var dir = Path.Combine(Root, "projects");
        if (!Directory.Exists(dir)) return [];
        var list = new List<Project>();
        foreach (var path in Directory.EnumerateFiles(dir, "project.json", SearchOption.AllDirectories))
            list.Add(await Read<Project>(path, ct));
        return list.OrderBy(p => p.Name).ToArray();
    }
    public async Task<string> PutArtifactAsync(string projectId, byte[] png, CancellationToken ct = default)
    {
        await RequireProject(projectId, ct);
        using var decoded = ImageComparer.Decode(png);
        var hash = Snapshot.Hash(png);
        await AtomicWrite(ArtifactPath(projectId, hash), png, false, ct);
        return hash;
    }
    public async Task<byte[]> GetArtifactAsync(string projectId, string hash, CancellationToken ct = default)
    {
        var path = ArtifactPath(projectId, hash);
        if (new FileInfo(path).Length > ImageComparer.MaxArtifactBytes) throw new InvalidDataException("Artifact is too large.");
        var bytes = await File.ReadAllBytesAsync(path, ct);
        if (Snapshot.Hash(bytes) != hash) throw new InvalidDataException("Artifact hash does not match its content.");
        return bytes;
    }
    public async Task SaveRunAsync(RunManifest run, CancellationToken ct = default)
    {
        VisualJson.Schema(run.SchemaVersion);
        await RequireProject(run.ProjectId, ct);
        if (run.Results.Select(r => r.Snapshot.Key).Distinct().Count() != run.Results.Count)
            throw new InvalidDataException("Duplicate snapshot identity in run.");
        await Write(Path.Combine(ProjectPath(run.ProjectId), "runs", Id(run.Id) + ".json"), run, false, ct);
    }
    public async Task<RunManifest> GetRunAsync(string projectId, string runId, CancellationToken ct = default)
    {
        var run = await Read<RunManifest>(Path.Combine(ProjectPath(projectId), "runs", Id(runId) + ".json"), ct);
        VisualJson.Schema(run.SchemaVersion);
        return run;
    }
    public async Task<IReadOnlyList<RunManifest>> ListRunsAsync(string projectId, CancellationToken ct = default)
    {
        var dir = Path.Combine(ProjectPath(projectId), "runs");
        if (!Directory.Exists(dir)) return [];
        var runs = new List<RunManifest>();
        foreach (var path in Directory.EnumerateFiles(dir, "*.json"))
            runs.Add(await GetRunAsync(projectId, Path.GetFileNameWithoutExtension(path), ct));
        return runs.OrderByDescending(r => r.StartedAt).ToArray();
    }
    private sealed record ChannelPointer(string Name, string Revision);
    public async Task<BaselineRevision?> GetBaselineAsync(string projectId, string channel, CancellationToken ct = default)
    {
        var path = ChannelPath(projectId, channel);
        if (!File.Exists(path)) return null;
        var pointer = await Read<ChannelPointer>(path, ct);
        return await GetRevisionAsync(projectId, pointer.Revision, ct)
            ?? throw new InvalidDataException("Channel refers to a missing revision.");
    }
    public async Task<BaselineRevision?> GetRevisionAsync(string projectId, string revisionId, CancellationToken ct = default)
    {
        var path = Path.Combine(ProjectPath(projectId), "revisions", Id(revisionId) + ".json");
        if (!File.Exists(path)) return null;
        var revision = await Read<BaselineRevision>(path, ct);
        VisualJson.Schema(revision.SchemaVersion);
        return revision;
    }
    public async Task CommitBaselineAsync(string projectId, string channel, string? expectedRevision,
        BaselineRevision revision, CancellationToken ct = default)
    {
        await RequireProject(projectId, ct);
        VisualJson.Schema(revision.SchemaVersion);
        if (revision.Parent != expectedRevision) throw new InvalidDataException("Revision parent must equal the expected channel revision.");
        if (string.IsNullOrWhiteSpace(revision.Actor) || string.IsNullOrWhiteSpace(revision.Reason))
            throw new InvalidDataException("Actor and reason are required.");
        foreach (var (key, snapshot) in revision.Snapshots)
        {
            snapshot.Validate();
            if (key != snapshot.Key) throw new InvalidDataException("Invalid baseline snapshot key.");
            using var image = ImageComparer.Decode(await GetArtifactAsync(projectId, snapshot.Artifact, ct));
            if (image.Width != snapshot.Width || image.Height != snapshot.Height) throw new InvalidDataException("Baseline dimensions do not match the image.");
        }
        var path = ChannelPath(projectId, channel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var channelLock = await AcquireLock(path + ".lock", ct);
        var current = await GetBaselineAsync(projectId, channel, ct);
        if (current?.Id != expectedRevision) throw new RevisionConflictException("Baseline changed. Recompare against the current revision before approving.");
        await Write(Path.Combine(ProjectPath(projectId), "revisions", Id(revision.Id) + ".json"), revision, false, ct);
        await Write(path, new ChannelPointer(channel, revision.Id), true, ct);
    }
    private static async Task<FileStream> AcquireLock(string path, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < deadline) { await Task.Delay(40, ct); }
        }
    }
}
