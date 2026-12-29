using Jc.Visual.Core;
using Jc.Visual.Storage.FileSystem;
using Jc.Visual.Cli;
using SkiaSharp;
using Xunit;

namespace Jc.Visual.Tests;

public sealed class VisualTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "jcv-tests-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    internal static byte[] Png(int width = 2, int height = 2, SKColor? color = null, bool changeOne = false)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        bitmap.Erase(color ?? SKColors.White);
        if (changeOne) bitmap.SetPixel(1, 0, SKColors.Red);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
    internal static Snapshot Entry(byte[] png, string id = "screen", string projectVariant = "light")
    {
        using var image = ImageComparer.Decode(png);
        return new(id, "suite", new("linux", "x64", "fonts-renderer-v1"),
            new(image.Width, image.Height, 1, projectVariant, "en-GB"), Snapshot.Hash(png), image.Width, image.Height, new());
    }
    private async Task<FileVisualStore> Store()
    {
        var store = new FileVisualStore(root);
        await store.RegisterProjectAsync(new("app", "App"));
        return store;
    }
    private static async Task<RunManifest> Run(IVisualStore store, byte[] png, string channel = "main", string id = "screen", int exit = 0)
    {
        var engine = new VisualEngine(store);
        var start = await engine.BeginAsync("app", channel);
        return await engine.CompleteAsync(start, [Entry(png, id)], (_, _) => Task.FromResult(png), exit);
    }
    [Fact] public void Exact_diff_reports_pixel_bounds()
    {
        var result = ImageComparer.Compare(Png(), Png(changeOne: true), new());
        Assert.False(result.Matched); Assert.Equal(1, result.ChangedPixels);
        Assert.Equal(0.25, result.Ratio); Assert.Equal(new PixelBounds(1, 0, 1, 1), result.Bounds);
        Assert.True(ImageComparer.Compare(Png(), Png(), new()).Matched);
    }
    [Fact] public void Tolerance_and_ratio_boundaries_are_inclusive()
    {
        var a = Png(color: new SKColor(100, 100, 100)); var b = Png(color: new SKColor(102, 100, 100));
        Assert.True(ImageComparer.Compare(a, b, new(2)).Matched);
        Assert.False(ImageComparer.Compare(a, b, new(1)).Matched);
        Assert.True(ImageComparer.Compare(Png(), Png(changeOne: true), new(0, 0.25)).Matched);
        Assert.False(ImageComparer.Compare(Png(), Png(changeOne: true), new(0, 0.249)).Matched);
    }
    [Fact] public void Dimension_changes_fail_even_with_full_tolerance()
    {
        var result = ImageComparer.Compare(Png(2, 3), Png(3, 2), new(255, 1));
        Assert.False(result.Matched); Assert.True(result.ChangedPixels > 0);
    }
    [Fact] public void Alpha_is_compared_and_bad_pngs_rejected()
    {
        Assert.False(ImageComparer.Compare(Png(color: new SKColor(255, 255, 255, 100)), Png(), new()).Matched);
        Assert.Throws<InvalidDataException>(() => ImageComparer.Decode([1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => ImageComparer.Decode(Png()[..24]));
        Assert.Throws<InvalidDataException>(() => ImageComparer.Compare(Png(), Png(), new(-1)));
        Assert.Throws<InvalidDataException>(() => new ComparisonPolicy(0, double.NaN).Validate());
    }
    [Fact] public async Task First_baseline_then_changed_run_and_selective_approval()
    {
        var store = await Store(); var engine = new VisualEngine(store); var png = Png();
        var first = await Run(store, png);
        Assert.Equal(VisualStatus.New, Assert.Single(first.Results).Status); Assert.False(first.Passed);
        var approved = await engine.ApproveAsync("app", new(first.Id, null, [first.Results[0].Snapshot.Key], "tester", "Initial"));
        var matched = await Run(store, png); Assert.True(matched.Passed);
        var start = await engine.BeginAsync("app", "main"); var changed = Png(changeOne: true); var extra = Entry(png, "other");
        var run = await engine.CompleteAsync(start, [Entry(changed), extra], (hash, _) => Task.FromResult(hash == extra.Artifact ? png : changed));
        Assert.Equal(VisualStatus.Changed, run.Results[0].Status);
        await engine.ApproveAsync("app", new(run.Id, approved.Id, [extra.Key], "tester", "Add one"));
        var baseline = (await store.GetBaselineAsync("app", "main"))!;
        Assert.Equal(png, await store.GetArtifactAsync("app", baseline.Snapshots[first.Results[0].Snapshot.Key].Artifact));
        Assert.Equal(2, baseline.Snapshots.Count);
        Assert.Equal(approved.Id, baseline.Parent); Assert.Equal(run.Id, baseline.SourceRun);
        // Old run and revision remain immutable after approval.
        Assert.Equal(VisualStatus.New, (await store.GetRunAsync("app", first.Id)).Results[0].Status);
        Assert.Single((await store.GetRevisionAsync("app", approved.Id))!.Snapshots);
    }
    [Fact] public async Task Stale_and_concurrent_approvals_cannot_overwrite()
    {
        var store = await Store(); var engine = new VisualEngine(store);
        var first = await Run(store, Png()); var second = await Run(store, Png(), id: "other");
        var attempts = await Task.WhenAll(new[] { first, second }.Select(async run =>
        {
            try { await engine.ApproveAsync("app", new(run.Id, null, [run.Results[0].Snapshot.Key], "tester", "Race")); return true; }
            catch (RevisionConflictException) { return false; }
        }));
        Assert.Single(attempts, v => v);
        var stale = attempts[0] ? second : first;
        await Assert.ThrowsAsync<RevisionConflictException>(() => engine.ApproveAsync("app", new(stale.Id, null, [stale.Results[0].Snapshot.Key], "tester", "Stale")));
    }
    [Fact] public async Task Failed_runs_and_empty_selections_cannot_be_approved()
    {
        var store = await Store(); var engine = new VisualEngine(store);
        var failed = await Run(store, Png(), exit: 7);
        Assert.Equal(7, failed.TestExitCode); Assert.Equal(RunState.Error, failed.State);
        Assert.NotEmpty(await store.GetArtifactAsync("app", failed.Results[0].Snapshot.Artifact));
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.ApproveAsync("app", new(failed.Id, null, [failed.Results[0].Snapshot.Key], "tester", "No")));
        var run = await Run(store, Png());
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.ApproveAsync("app", new(run.Id, null, [], "tester", "No")));
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.ApproveAsync("app", new(run.Id, null, ["unknown"], "tester", "No")));
        var empty = await engine.CompleteAsync(await engine.BeginAsync("app", "empty"), [], (_, _) => Task.FromResult(Png()));
        Assert.Equal(RunState.Error, empty.State);
    }
    [Fact] public async Task Fork_retirement_environment_and_project_isolation()
    {
        var store = await Store(); var engine = new VisualEngine(store);
        var run = await Run(store, Png());
        var revision = await engine.ApproveAsync("app", new(run.Id, null, [run.Results[0].Snapshot.Key], "tester", "Initial"));
        var fork = await engine.ForkAsync("app", "main", "feature/change", "tester", "Fork");
        Assert.True((await Run(store, Png(), "feature/change")).Passed);
        await engine.RemoveAsync("app", "feature/change", fork.Id, [run.Results[0].Snapshot.Key], "tester", "Retired");
        Assert.Empty((await store.GetBaselineAsync("app", "feature/change"))!.Snapshots);
        Assert.Single((await store.GetBaselineAsync("app", "main"))!.Snapshots);
        Assert.Equal(revision.Id, (await store.GetBaselineAsync("app", "main"))!.Id);
        await store.RegisterProjectAsync(new("other", "Other"));
        Assert.Null(await store.GetBaselineAsync("other", "main"));
        var entry = Entry(Png()); Assert.NotEqual(entry.Key, (entry with { Environment = entry.Environment with { Profile = "different-fonts" } }).Key);
        Assert.NotEqual(entry.Key, (entry with { Variant = entry.Variant with { Theme = "dark" } }).Key);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.GetArtifactAsync("../escape", entry.Artifact));
    }
    [Fact] public async Task Corruption_and_incomplete_writes_do_not_become_baselines()
    {
        var store = await Store(); var png = Png(); var hash = await store.PutArtifactAsync("app", png);
        await File.WriteAllBytesAsync(Path.Combine(root, "projects", "app", "artifacts", hash + ".png"), Png(changeOne: true));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.GetArtifactAsync("app", hash));
        Directory.CreateDirectory(Path.Combine(root, "projects", "app", "runs"));
        await File.WriteAllTextAsync(Path.Combine(root, "projects", "app", "runs", "interrupted.tmp"), "{");
        Assert.Empty(await store.ListRunsAsync("app"));
        var engine = new VisualEngine(store);
        var broken = await engine.CompleteAsync(await engine.BeginAsync("app", "main"), [Entry(png)], (_, _) => Task.FromResult(Png(changeOne: true)));
        Assert.Equal(VisualStatus.Error, broken.Results[0].Status);
        Assert.Null(await store.GetBaselineAsync("app", "main"));
    }
    [Fact] public async Task Generic_bundle_parallel_writes_duplicate_detection_and_schema_checks()
    {
        var bundle = Path.Combine(root, "bundle"); var png = Png();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => CaptureFiles.WriteAsync(bundle, "id-" + i, "suite", new("linux", "x64", "v1"), new(2, 2, 1, "light", "en-GB"), png)));
        var captured = await CaptureFiles.ReadAsync(bundle); Assert.Null(captured.Error); Assert.Equal(8, captured.Snapshots.Count);
        await Assert.ThrowsAsync<IOException>(() => CaptureFiles.WriteAsync(bundle, "id-0", "suite", new("linux", "x64", "v1"), new(2, 2, 1, "light", "en-GB"), png));
        await File.WriteAllTextAsync(Path.Combine(bundle, "manifest.json"), VisualJson.Write(new CaptureBundle(1, [captured.Snapshots[0]])));
        Assert.Contains("Duplicate", (await CaptureFiles.ReadAsync(bundle)).Error);
        await File.WriteAllTextAsync(Path.Combine(bundle, "manifest.json"), "{\"schemaVersion\":99,\"snapshots\":[]}");
        Assert.Contains("Unsupported schema", (await CaptureFiles.ReadAsync(bundle)).Error);
        await Assert.ThrowsAsync<InvalidDataException>(() => CaptureFiles.ReadArtifactAsync(bundle, "../escape"));
    }
    [Fact] public async Task Portable_report_contains_images_and_no_store_dependency()
    {
        var store = await Store(); var run = await Run(store, Png());
        var output = Path.Combine(root, "report");
        await ReviewServer.ExportAsync(store, "app", run.Id, output);
        var html = await File.ReadAllTextAsync(Path.Combine(output, "index.html"));
        Assert.Contains("data:image/png;base64,", html); Assert.Contains("\"offline\": true", html);
        Assert.DoesNotContain("__BOOTSTRAP__", html); Assert.DoesNotContain(root, html);
        Assert.True(File.Exists(Path.Combine(output, "review.js"))); Assert.True(File.Exists(Path.Combine(output, "review.css")));
    }
    [Fact] public async Task Immutable_run_rejects_different_content()
    {
        var store = await Store(); var run = await Run(store, Png());
        await store.SaveRunAsync(run);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveRunAsync(run with { TestExitCode = 9 }));
    }
    [Fact] public async Task Identical_and_zero_change_matches_omit_diff_artifact_while_changed_pixels_keep_it()
    {
        var store = await Store(); var engine = new VisualEngine(store);
        var baselinePng = Png(color: new SKColor(100, 100, 100));
        var initial = await Run(store, baselinePng);
        await engine.ApproveAsync("app", new(initial.Id, null, [initial.Results[0].Snapshot.Key], "tester", "Initial"));
        var artifactsDir = Path.Combine(root, "projects", "app", "artifacts");
        var artifactsBefore = Directory.GetFiles(artifactsDir).Length;

        var identical = await Run(store, baselinePng);
        var identicalResult = Assert.Single(identical.Results);
        Assert.Equal(VisualStatus.Matched, identicalResult.Status);
        Assert.Null(identicalResult.DiffArtifact);
        Assert.Equal(0, identicalResult.ChangedPixels);
        Assert.Equal(artifactsBefore, Directory.GetFiles(artifactsDir).Length);

        var withinTolerancePng = Png(color: new SKColor(102, 100, 100));
        var withinTolerance = Entry(withinTolerancePng) with { Policy = new(ChannelTolerance: 2) };
        var tolStart = await engine.BeginAsync("app", "main");
        var tolRun = await engine.CompleteAsync(tolStart, [withinTolerance], (_, _) => Task.FromResult(withinTolerancePng));
        var tolResult = Assert.Single(tolRun.Results);
        Assert.Equal(VisualStatus.Matched, tolResult.Status);
        Assert.Null(tolResult.DiffArtifact);
        Assert.Equal(0, tolResult.ChangedPixels);

        var onePixelPng = Png(color: new SKColor(100, 100, 100), changeOne: true);
        var allowedRatio = Entry(onePixelPng) with { Policy = new(MaxChangedPixelRatio: 0.25) };
        var ratioStart = await engine.BeginAsync("app", "main");
        var ratioRun = await engine.CompleteAsync(ratioStart, [allowedRatio], (_, _) => Task.FromResult(onePixelPng));
        var ratioResult = Assert.Single(ratioRun.Results);
        Assert.Equal(VisualStatus.Matched, ratioResult.Status);
        Assert.NotNull(ratioResult.DiffArtifact);
        Assert.Equal(1, ratioResult.ChangedPixels);
    }
}
