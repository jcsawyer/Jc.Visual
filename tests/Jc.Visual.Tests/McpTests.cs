using System.Diagnostics;
using System.Text.Json;
using Jc.Visual.Cli;
using Jc.Visual.Core;
using Jc.Visual.Storage.FileSystem;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SkiaSharp;
using Xunit;

namespace Jc.Visual.Tests;

public sealed class McpTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "jcv mcp-" + Guid.NewGuid().ToString("N"));
    private FileVisualStore Store => new(Path.Combine(root, "store"));
    private VisualConfig Config => new(1, "sample", "Sample", "store");
    private static string Dotnet => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
    private string ConfigPath => Path.Combine(root, "jcv.json");
    private string TargetsPath => Path.Combine(root, "jcv.mcp.json");
    private string Bundle => Path.Combine(root, "input");
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private async Task<Snapshot> SetupAsync()
    {
        Directory.CreateDirectory(root);
        await Store.RegisterProjectAsync(new("sample", "Sample"));
        await File.WriteAllTextAsync(ConfigPath, VisualJson.Write(Config));
        var targets = new[] { "capture", "fail", "wait", "tree", "timeout" }.Select(name => new McpTarget(name,
            Dotnet, [typeof(TestProducer.Marker).Assembly.Location, name == "timeout" ? "wait" : name, Bundle],
            TimeoutSeconds: name == "timeout" ? 1 : 30)).ToArray();
        await File.WriteAllTextAsync(TargetsPath, VisualJson.Write(new McpTargetConfig(1, targets)));
        return await CaptureFiles.WriteAsync(Bundle, "screen", "visual", RenderEnvironment.Current("test-v1"),
            new(2, 2, 1, "light", "en-GB"), VisualTests.Png());
    }

    private async Task<McpClient> ConnectAsync() => await McpClient.CreateAsync(new StdioClientTransport(new()
    {
        // The MCP SDK wraps Windows commands in cmd /c, which mishandles a host path containing spaces.
        Command = "dotnet", Arguments = [typeof(Commands).Assembly.Location, "mcp", "--config", ConfigPath, "--targets", TargetsPath],
        WorkingDirectory = Path.GetTempPath(), ShutdownTimeout = TimeSpan.FromSeconds(25)
    }), cancellationToken: TestContext.Current.CancellationToken);

    private static async Task<CallToolResult> CallAsync(McpClient client, string name, Dictionary<string, object?>? arguments = null) =>
        await client.CallToolAsync(name, arguments, cancellationToken: TestContext.Current.CancellationToken);
    private static JsonElement Data(CallToolResult result)
    {
        Assert.False(result.IsError is true, string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        Assert.NotNull(result.StructuredContent);
        return JsonSerializer.SerializeToElement(result.StructuredContent);
    }
    private static async Task<JsonElement> WaitAsync(McpClient client, string id, bool ready = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var data = Data(await CallAsync(client, "get_operation", new() { ["operationId"] = id }));
            if (ready ? data.GetProperty("stdoutTail").GetString()!.Contains("READY") : data.GetProperty("state").GetString() != "running") return data;
            await Task.Delay(25, timeout.Token);
        }
    }

    [Fact]
    public async Task Stdio_run_inspect_images_approve_externally_and_recompare()
    {
        var snapshot = await SetupAsync();
        await using var client = await ConnectAsync();
        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(11, tools.Count);
        Assert.DoesNotContain(tools, t => t.Name.Contains("approve"));
        Assert.All(tools.Where(t => t.Name != "get_snapshot_image"), t => Assert.NotNull(t.ProtocolTool.OutputSchema));
        Assert.Single(Data(await CallAsync(client, "list_projects")).GetProperty("projects").EnumerateArray());
        Assert.Equal(5, Data(await CallAsync(client, "list_targets")).GetProperty("targets").GetArrayLength());
        var started = Data(await CallAsync(client, "start_run", new() { ["target"] = "capture" }));
        var id = started.GetProperty("runId").GetString()!;
        var finished = await WaitAsync(client, id);
        Assert.Equal("completed", finished.GetProperty("state").GetString());
        Assert.Equal(1, finished.GetProperty("run").GetProperty("new").GetInt32());
        Assert.True(finished.GetProperty("stdoutTail").GetString()!.Length <= 8192);
        Assert.Contains("READY", finished.GetProperty("stdoutTail").GetString());
        Assert.Contains("eeee", finished.GetProperty("stderrTail").GetString());
        var run = Data(await CallAsync(client, "get_run", new() { ["runId"] = id, ["status"] = "new", ["limit"] = 1 }));
        Assert.Equal(snapshot.Key, run.GetProperty("results").GetProperty("items")[0].GetProperty("key").GetString());
        Assert.Equal("new", run.GetProperty("results").GetProperty("items")[0].GetProperty("comparison").GetProperty("status").GetString());
        var image = await CallAsync(client, "get_snapshot_image", new() { ["runId"] = id, ["snapshotKey"] = snapshot.Key });
        Assert.False(image.IsError is true);
        using (var decoded = ImageComparer.Decode(Assert.Single(image.Content.OfType<ImageContentBlock>()).DecodedData.ToArray())) Assert.Equal(2, decoded.Width);
        Assert.True((await CallAsync(client, "get_snapshot_image", new() { ["runId"] = id, ["snapshotKey"] = snapshot.Key, ["kind"] = "baseline" })).IsError);
        var engine = new VisualEngine(Store);
        await engine.ApproveAsync("sample", new(id, null, [snapshot.Key], "reviewer", "Reviewed externally"));
        Assert.Equal(1, Data(await CallAsync(client, "recompare_run", new() { ["runId"] = id })).GetProperty("matched").GetInt32());
        var second = Data(await CallAsync(client, "ingest_bundle", new() { ["directory"] = "input" }));
        Assert.True(second.GetProperty("passed").GetBoolean());
        var baselineImage = await CallAsync(client, "get_snapshot_image", new() { ["runId"] = second.GetProperty("id").GetString(), ["snapshotKey"] = snapshot.Key, ["kind"] = "baseline" });
        Assert.False(baselineImage.IsError is true); Assert.Single(baselineImage.Content.OfType<ImageContentBlock>());
        Assert.True((await CallAsync(client, "get_snapshot_image", new() { ["runId"] = second.GetProperty("id").GetString(), ["snapshotKey"] = snapshot.Key, ["kind"] = "diff" })).IsError);
        var page = Data(await CallAsync(client, "list_runs", new() { ["limit"] = 1 }));
        Assert.Equal(3, page.GetProperty("total").GetInt32());
        Assert.Equal(1, page.GetProperty("nextOffset").GetInt32());
        Assert.Single(Data(await CallAsync(client, "get_baseline")).GetProperty("snapshots").GetProperty("items").EnumerateArray());
        Assert.Equal(0, Data(await CallAsync(client, "get_baseline", new() { ["channel"] = "missing" })).GetProperty("snapshots").GetProperty("total").GetInt32());
        using (var changed = new SKBitmap(2, 2))
        {
            changed.Erase(SKColors.Black);
            using var png = changed.Encode(SKEncodedImageFormat.Png, 100);
            await CaptureFiles.WriteAsync(Path.Combine(root, "changed"), snapshot.Id, snapshot.Suite, snapshot.Environment, snapshot.Variant, png.ToArray());
        }
        var changedRun = Data(await CallAsync(client, "ingest_bundle", new() { ["directory"] = "changed" }));
        Assert.Equal(1, changedRun.GetProperty("changed").GetInt32());
        var diff = await CallAsync(client, "get_snapshot_image", new() { ["runId"] = changedRun.GetProperty("id").GetString(), ["snapshotKey"] = snapshot.Key, ["kind"] = "diff" });
        Assert.False(diff.IsError is true);
        using (var decoded = ImageComparer.Decode(Assert.Single(diff.Content.OfType<ImageContentBlock>()).DecodedData.ToArray())) Assert.Equal(2, decoded.Width);
        foreach (var args in new Dictionary<string, object?>[] { new() { ["limit"] = 201 }, new() { ["offset"] = -1 }, new() { ["projectId"] = "unknown" } })
            Assert.True((await CallAsync(client, "list_runs", args)).IsError);
        Assert.True((await CallAsync(client, "get_run", new() { ["runId"] = "../bad" })).IsError);
        Assert.True((await CallAsync(client, "get_run", new() { ["runId"] = id, ["status"] = "invalid" })).IsError);
        Assert.True((await CallAsync(client, "get_snapshot_image", new() { ["runId"] = id, ["snapshotKey"] = "unknown" })).IsError);
        Assert.True((await CallAsync(client, "start_run", new() { ["target"] = "arbitrary-command" })).IsError);
        Assert.True((await CallAsync(client, "ingest_bundle", new() { ["directory"] = "../outside" })).IsError);
        Assert.True((await CallAsync(client, "get_operation", new() { ["operationId"] = "unknown" })).IsError);
    }

    [Fact]
    public async Task Busy_cancellation_timeout_failed_tests_and_pinned_baseline()
    {
        var snapshot = await SetupAsync();
        await using var client = await ConnectAsync();
        var start = Data(await CallAsync(client, "start_run", new() { ["target"] = "wait" }));
        var id = start.GetProperty("runId").GetString()!;
        await WaitAsync(client, id, ready: true);
        Assert.True((await CallAsync(client, "start_run", new() { ["target"] = "capture" })).IsError);
        var ingested = Data(await CallAsync(client, "ingest_bundle", new() { ["directory"] = "input" }));
        await new VisualEngine(Store).ApproveAsync("sample", new(ingested.GetProperty("id").GetString()!, null, [snapshot.Key], "reviewer", "Advance while running"));
        Data(await CallAsync(client, "cancel_operation", new() { ["operationId"] = id }));
        var cancelled = await WaitAsync(client, id);
        Assert.Equal("cancelled", cancelled.GetProperty("state").GetString());
        var partial = await Store.GetRunAsync("sample", id);
        Assert.Null(partial.BaselineRevision);
        Assert.Equal(RunState.Error, partial.State);
        Assert.Equal(VisualStatus.New, Assert.Single(partial.Results).Status);
        foreach (var target in new[] { "timeout", "fail" })
        {
            var next = Data(await CallAsync(client, "start_run", new() { ["target"] = target }));
            var result = await WaitAsync(client, next.GetProperty("runId").GetString()!);
            Assert.Equal(target == "timeout" ? "timedOut" : "completed", result.GetProperty("state").GetString());
            Assert.False(result.GetProperty("run").GetProperty("passed").GetBoolean());
            Assert.Equal(target == "fail" ? 7 : -1, result.GetProperty("run").GetProperty("testExitCode").GetInt32());
        }
    }

    [Fact]
    public async Task Shutdown_terminates_descendants_and_persists_partial_captures()
    {
        await SetupAsync();
        var client = await ConnectAsync();
        string? id = null;
        try
        {
            id = Data(await CallAsync(client, "start_run", new() { ["target"] = "tree" })).GetProperty("runId").GetString()!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var pidPath = Path.Combine(Bundle, "child.pid");
            int pid;
            while (true)
            {
                try
                {
                    pid = int.Parse(await File.ReadAllTextAsync(pidPath, timeout.Token));
                    break;
                }
                catch (IOException) { await Task.Delay(25, timeout.Token); }
            }
            await client.DisposeAsync();
            try { using var child = Process.GetProcessById(pid); Assert.True(child.HasExited); }
            catch (ArgumentException) { /* Process was reaped. */ }
            Assert.Equal(RunState.Error, (await Store.GetRunAsync("sample", id)).State);
        }
        finally { await client.DisposeAsync(); }
    }

    [Fact]
    public async Task Bundle_validation_missing_images_corruption_and_preview_dimensions()
    {
        await SetupAsync();
        var context = await McpContext.LoadAsync(Store, Config, TargetsPath);
        await using var operations = new McpOperations(context);
        var tools = new McpTools(context, operations);
        var empty = Path.Combine(root, "empty"); Directory.CreateDirectory(empty);
        Assert.Equal(RunState.Error, (await tools.IngestBundle("empty")).State);
        await File.WriteAllTextAsync(Path.Combine(empty, "manifest.json"), "invalid json");
        Assert.Equal(RunState.Error, (await tools.IngestBundle("empty")).State);
        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Combine(root, "link");
            Directory.CreateSymbolicLink(link, Path.GetTempPath());
            Assert.Throws<InvalidDataException>(() => context.BundlePath("link"));
            File.CreateSymbolicLink(Path.Combine(Bundle, "linked.png"), Path.Combine(Bundle, "artifacts", Directory.GetFiles(Path.Combine(Bundle, "artifacts")).Select(Path.GetFileName).First()!));
            Assert.Throws<InvalidDataException>(() => context.BundlePath("input"));
            File.Delete(Path.Combine(Bundle, "linked.png")); Directory.Delete(link);
        }
        using var bitmap = new SKBitmap(2000, 1000);
        bitmap.Erase(SKColors.Coral);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var snapshot = await CaptureFiles.WriteAsync(Path.Combine(root, "large"), "large", "visual", RenderEnvironment.Current("test-v1"), new(2000, 1000, 1, "light", "en-GB"), png.ToArray());
        var run = await tools.IngestBundle("large");
        var result = await tools.GetSnapshotImage(run.Id, snapshot.Key);
        using var preview = ImageComparer.Decode(Assert.Single(result.Content.OfType<ImageContentBlock>()).DecodedData.ToArray());
        Assert.Equal(1600, preview.Width); Assert.Equal(800, preview.Height);
        var artifact = Path.Combine(root, "store", "projects", "sample", "artifacts", snapshot.Artifact + ".png");
        await File.WriteAllBytesAsync(artifact, VisualTests.Png());
        await Assert.ThrowsAsync<McpException>(() => tools.GetSnapshotImage(run.Id, snapshot.Key));
        File.Delete(artifact);
        await Assert.ThrowsAsync<McpException>(() => tools.GetSnapshotImage(run.Id, snapshot.Key));
    }

    [Fact]
    public async Task Target_configuration_validation_and_process_start_failure()
    {
        await SetupAsync();
        foreach (var settings in new[]
        {
            new McpTargetConfig(2, []),
            new McpTargetConfig(1, [new("same", "dotnet", []), new("same", "dotnet", [])]),
            new McpTargetConfig(1, [new("bad-timeout", "dotnet", [], TimeoutSeconds: 0)]),
            new McpTargetConfig(1, [new("missing-command", "", [])])
        })
        {
            await File.WriteAllTextAsync(TargetsPath, VisualJson.Write(settings));
            await Assert.ThrowsAsync<InvalidDataException>(() => McpContext.LoadAsync(Store, Config, TargetsPath));
        }
        await File.WriteAllTextAsync(TargetsPath, VisualJson.Write(new McpTargetConfig(1,
            [new("missing", Path.Combine(root, "missing-executable"), [])])));
        await using var client = await ConnectAsync();
        var id = Data(await CallAsync(client, "start_run", new() { ["target"] = "missing" })).GetProperty("runId").GetString()!;
        var result = await WaitAsync(client, id);
        Assert.Equal("completed", result.GetProperty("state").GetString());
        Assert.Equal("error", result.GetProperty("run").GetProperty("state").GetString());
        Assert.Equal(-1, result.GetProperty("run").GetProperty("testExitCode").GetInt32());
    }
}
