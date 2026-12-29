using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Jc.Visual.Avalonia;
using Jc.Visual.Core;
using Jc.Visual.Cli;
using Jc.Visual.Storage.FileSystem;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Jc.Visual.Tests.CaptureTestApp))]

namespace Jc.Visual.Tests;

public sealed class CaptureTestApp : Application
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<CaptureTestApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
public sealed class CliAndCaptureTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "jcv-integration-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    [Fact] public async Task Cli_generic_producer_approval_recomparison_and_export()
    {
        var config = Path.Combine(root, "jcv.json"); var storePath = Path.Combine(root, "store"); var bundle = Path.Combine(root, "bundle");
        Assert.Equal(0, await Commands.ExecuteAsync(["init", "--config", config, "--project", "generic", "--store", storePath]));
        var entry = await CaptureFiles.WriteAsync(bundle, "other-framework", "screens", new("linux", "x64", "browser-v1"),
            new(2, 2, 1, "dark", "en-GB"), VisualTests.Png());
        Assert.Equal(1, await Commands.ExecuteAsync(["ingest", bundle, "--config", config]));
        var store = new FileVisualStore(storePath); var run = Assert.Single(await store.ListRunsAsync("generic"));
        Assert.Equal(0, await Commands.ExecuteAsync(["approve", run.Id, "--config", config, "--snapshot", entry.Key, "--reason", "Reviewed"]));
        Assert.Equal(0, await Commands.ExecuteAsync(["recompare", run.Id, "--config", config]));
        Assert.Equal(0, await Commands.ExecuteAsync(["ingest", bundle, "--config", config]));
        Assert.Equal(0, await Commands.ExecuteAsync(["report", run.Id, "--config", config, "--output", Path.Combine(root, "report")]));
        Assert.Equal(2, await Commands.ExecuteAsync(["ingest", bundle, "--config", config, "--unknown", "bad"]));
    }
    [Fact] public async Task Capture_is_deterministic_restores_state_and_rejects_unsupported_scale()
    {
        // Keep the assembly session alive; per-test disposal races with Avalonia 11's startup.
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(CaptureTestApp).Assembly);
        await session.Dispatch(async () =>
        {
            var border = new Border { Background = Brushes.Coral };
            var window = new Window { Width = 50, Height = 50, Content = border };
            var options = new CaptureOptions { Width = 100, Height = 80, OutputDirectory = root, Culture = "fr-FR" };
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                var a = await VisualCapture.CaptureAsync(window, "a", options);
                var b = await VisualCapture.CaptureAsync(window, "b", options);
                Assert.Equal(a.Artifact, b.Artifact); Assert.Equal(100, a.Width); Assert.Equal(80, a.Height);
                Assert.Equal(50, window.Width); Assert.Equal(50, window.Height);
                Assert.Equal(culture, System.Globalization.CultureInfo.CurrentCulture);
                Assert.True(window.IsVisible);
                await Assert.ThrowsAsync<NotSupportedException>(() => VisualCapture.CaptureAsync(window, "scale", options with { Scale = 2 }));
                Assert.Equal(50, window.Width);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VisualCapture.CaptureAsync(window, "timeout", options with
                {
                    Timeout = TimeSpan.FromMilliseconds(30), Ready = ct => Task.Delay(Timeout.InfiniteTimeSpan, ct)
                }));
                Assert.Equal(culture, System.Globalization.CultureInfo.CurrentCulture);
            }
            finally { window.Close(); }
            return true;
        }, TestContext.Current.CancellationToken);
    }
    [Fact] public async Task DisableTransitions_clears_and_restores_transitions_during_capture()
    {
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(CaptureTestApp).Assembly);
        await session.Dispatch(async () =>
        {
            var transitions = new Transitions { new DoubleTransition { Property = global::Avalonia.Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(200) } };
            var border = new Border { Background = Brushes.Coral, Transitions = transitions };
            var window = new Window { Width = 50, Height = 50, Content = border };
            var options = new CaptureOptions
            {
                Width = 100, Height = 80, OutputDirectory = root, DisableTransitions = true,
                Ready = _ =>
                {
                    Assert.Null(border.Transitions);
                    return Task.CompletedTask;
                }
            };
            try
            {
                await VisualCapture.CaptureAsync(window, "transitions", options);
                Assert.Same(transitions, border.Transitions);
                VisualCapture.DisableTransitions(window);
                Assert.Null(border.Transitions);
            }
            finally { window.Close(); }
            return true;
        }, TestContext.Current.CancellationToken);
    }
}
