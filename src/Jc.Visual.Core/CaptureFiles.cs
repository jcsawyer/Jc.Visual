namespace Jc.Visual.Core;

/// <summary>A language-neutral bundle is manifest.json plus artifacts/{sha256}.png.
/// Parallel .NET capture workers instead append one snapshots/{key}.json per checkpoint.</summary>
public static class CaptureFiles
{
    public static async Task<Snapshot> WriteAsync(string directory, string id, string suite, RenderEnvironment environment,
        SnapshotVariant variant, byte[] png, ComparisonPolicy? policy = null, CancellationToken ct = default)
    {
        using var image = ImageComparer.Decode(png);
        var snapshot = new Snapshot(id, suite, environment, variant, Snapshot.Hash(png), image.Width, image.Height, policy ?? new());
        snapshot.Validate();
        Directory.CreateDirectory(Path.Combine(directory, "artifacts"));
        Directory.CreateDirectory(Path.Combine(directory, "snapshots"));
        await Append(Path.Combine(directory, "artifacts", snapshot.Artifact + ".png"), png, true, ct);
        await Append(Path.Combine(directory, "snapshots", snapshot.Key + ".json"),
            System.Text.Encoding.UTF8.GetBytes(VisualJson.Write(new CaptureBundle(1, [snapshot]))), false, ct);
        return snapshot;
    }
    private static async Task Append(string path, byte[] bytes, bool allowIdentical, CancellationToken ct)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, ct);
            try { File.Move(temp, path); }
            catch (IOException) when (allowIdentical && File.Exists(path))
            {
                if (!(await File.ReadAllBytesAsync(path, ct)).AsSpan().SequenceEqual(bytes)) throw;
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static async Task<(IReadOnlyList<Snapshot> Snapshots, string? Error)> ReadAsync(string directory, CancellationToken ct = default)
    {
        var files = new List<string>();
        var manifest = Path.Combine(directory, "manifest.json");
        if (File.Exists(manifest)) files.Add(manifest);
        var entries = Path.Combine(directory, "snapshots");
        if (Directory.Exists(entries)) files.AddRange(Directory.EnumerateFiles(entries, "*.json").Order());
        var snapshots = new Dictionary<string, Snapshot>();
        var errors = new List<string>();
        foreach (var file in files)
        {
            try
            {
                var bundle = VisualJson.Read<CaptureBundle>(await File.ReadAllTextAsync(file, ct));
                VisualJson.Schema(bundle.SchemaVersion);
                foreach (var snapshot in bundle.Snapshots)
                {
                    snapshot.Validate();
                    if (!snapshots.TryAdd(snapshot.Key, snapshot)) errors.Add($"Duplicate snapshot identity: {snapshot.Id}.");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
        return (snapshots.Values.ToArray(), errors.Count > 0 ? string.Join("\n", errors) : null);
    }
    public static Task<byte[]> ReadArtifactAsync(string directory, string hash, CancellationToken ct = default)
    {
        if (hash.Length != 64 || hash.Any(c => !char.IsAsciiHexDigitLower(c))) throw new InvalidDataException("Invalid artifact hash.");
        var path = Path.Combine(directory, "artifacts", hash + ".png");
        if (new FileInfo(path).Length > ImageComparer.MaxArtifactBytes) throw new InvalidDataException("Artifact exceeds 64 MiB.");
        return File.ReadAllBytesAsync(path, ct);
    }
}
