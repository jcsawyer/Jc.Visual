using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Diagnostics;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Jc.Visual.Core;

namespace Jc.Visual.Avalonia;

public sealed record CaptureOptions
{
    public double Width { get; init; } = 800;
    public double Height { get; init; } = 600;
    public double Scale { get; init; } = 1;
    public string Theme { get; init; } = "light";
    public string Culture { get; init; } = "en-GB";
    public string? Suite { get; init; }
    public string? RenderProfile { get; init; }
    public string? OutputDirectory { get; init; }
    public ComparisonPolicy? Policy { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);
    public bool DisableTransitions { get; init; }
    public Func<CancellationToken, Task>? Ready { get; init; }
}

public static class VisualCapture
{
    public static void DisableTransitions(global::Avalonia.Visual root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (!Dispatcher.UIThread.CheckAccess())
            throw new InvalidOperationException("DisableTransitions must run on the Avalonia UI thread (for example [AvaloniaFact]).");
        foreach (var animatable in root.GetVisualDescendants().Prepend(root).OfType<Animatable>())
            animatable.Transitions = null;
    }

    public static async Task<Snapshot> CaptureAsync(Control controlOrWindow, string snapshotId,
        CaptureOptions? options = null, CancellationToken ct = default)
    {
        options ??= new();
        // UI test runners install the dispatcher synchronization context. Do not create a competing UI thread.
        if (!Dispatcher.UIThread.CheckAccess()) throw new InvalidOperationException("CaptureAsync must run on the Avalonia UI thread (for example [AvaloniaFact]).");
        if (options.Width <= 0 || options.Height <= 0 || !double.IsFinite(options.Width) || !double.IsFinite(options.Height) ||
            options.Scale <= 0 || !double.IsFinite(options.Scale) || options.Timeout <= TimeSpan.Zero ||
            options.Theme is not ("light" or "dark")) throw new ArgumentException("Invalid viewport, scale, timeout or theme.");
        var output = options.OutputDirectory ?? Environment.GetEnvironmentVariable("JCV_BUNDLE")
            ?? throw new InvalidOperationException("Run through 'jcv run', or specify OutputDirectory.");
        var suite = options.Suite ?? Environment.GetEnvironmentVariable("JCV_SUITE") ?? "visual";
        var profile = options.RenderProfile ?? Environment.GetEnvironmentVariable("JCV_RENDER_PROFILE") ?? "default-v1";
        var policyJson = Environment.GetEnvironmentVariable("JCV_POLICY");
        var policy = options.Policy ?? (policyJson is null ? new ComparisonPolicy() : VisualJson.Read<ComparisonPolicy>(policyJson));
        bool ownsWindow = controlOrWindow is not Window;
        var window = controlOrWindow as Window ?? new Window { Content = controlOrWindow };
        var previousWidth = window.Width; var previousHeight = window.Height;
        var previousTheme = window.RequestedThemeVariant;
        var previousCulture = CultureInfo.CurrentCulture; var previousUiCulture = CultureInfo.CurrentUICulture;
        List<(Animatable Target, bool HasLocal, Transitions? Previous)>? savedTransitions = null;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(options.Culture);
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture;
            window.Width = options.Width; window.Height = options.Height;
            window.RequestedThemeVariant = options.Theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            window.Show();
            // Avalonia 11 headless uses 1x scaling. Reject unsupported requests instead of mislabelling images.
            if (Math.Abs(window.RenderScaling - options.Scale) > 0.001)
                throw new NotSupportedException($"Requested scale {options.Scale} but this headless platform renders at {window.RenderScaling}.");
            if (options.DisableTransitions)
            {
                Dispatcher.UIThread.RunJobs();
                savedTransitions = [];
                foreach (var animatable in window.GetVisualDescendants().Prepend(window).OfType<Animatable>())
                {
                    var diagnostic = animatable.GetDiagnostic(Animatable.TransitionsProperty);
                    var hasLocal = diagnostic.Priority == BindingPriority.LocalValue;
                    savedTransitions.Add((animatable, hasLocal, hasLocal ? diagnostic.Value as Transitions : null));
                    animatable.Transitions = null;
                }
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(options.Timeout);
            if (options.Ready is not null) await options.Ready(timeout.Token).WaitAsync(timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            // Theme/layout work can enqueue more work while rendering (notably on Avalonia 11).
            // Drain that work before reading the frame; never retry based on whether pixels match.
            for (var i = 0; i < 10; i++)
            {
                timeout.Token.ThrowIfCancellationRequested();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (!Dispatcher.UIThread.HasJobsWithPriority(DispatcherPriority.SystemIdle)) break;
            }
            Dispatcher.UIThread.RunJobs();
            using var frame = window.GetLastRenderedFrame() ?? throw new InvalidOperationException("No rendered frame. Configure UseSkia() and UseHeadlessDrawing = false.");
            using var buffer = new MemoryStream();
            frame.Save(buffer, PngBitmapEncoderOptions.Default);
            return await CaptureFiles.WriteAsync(output, snapshotId, suite, RenderEnvironment.Current(profile),
                new(options.Width, options.Height, window.RenderScaling, options.Theme, options.Culture), buffer.ToArray(), policy, ct);
        }
        finally
        {
            if (savedTransitions is not null && !ownsWindow)
            {
                foreach (var (target, hasLocal, previous) in savedTransitions)
                {
                    if (hasLocal) target.SetValue(Animatable.TransitionsProperty, previous);
                    else target.ClearValue(Animatable.TransitionsProperty);
                }
            }
            if (ownsWindow) { window.Close(); window.Content = null; }
            else { window.Width = previousWidth; window.Height = previousHeight; window.RequestedThemeVariant = previousTheme; }
            CultureInfo.CurrentCulture = previousCulture; CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }
}
