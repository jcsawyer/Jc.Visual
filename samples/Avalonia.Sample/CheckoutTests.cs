using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;
using Avalonia.Media;
using Avalonia.Animation;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Jc.Visual.Avalonia;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Avalonia.Sample.SampleApp))]

namespace Avalonia.Sample;

public sealed class SampleApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<SampleApp>().UseSkia().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class CheckoutTests
{
    [Theory]
    [InlineData("light", 640)]
    [InlineData("dark", 640)]
    [InlineData("light", 960)]
    [InlineData("dark", 960)]
    public async Task Checkout_checkpoints(string theme, int width)
    {
        // Reuse the assembly's dispatcher to avoid Avalonia 11's StartNew/Dispose race.
        // Dispatch still creates an isolated application for each test.
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(SampleApp).Assembly);
        await session.Dispatch(async () =>
        {
            var heading = new TextBlock { Text = "Review your order", FontSize = 28, FontWeight = FontWeight.SemiBold };
            var status = new TextBlock { Text = "One item · £24.00", FontSize = 16 };
            var confirm = new Button { Content = "Confirm order" };
            confirm.Click += (_, _) => { status.Text = "Order confirmed"; confirm.IsEnabled = false; };
            var panel = new StackPanel { Margin = new Thickness(32), Spacing = 20, Children = { heading, status, confirm } };
            var window = new Window
            {
                Content = panel, FontFamily = new FontFamily("avares://Avalonia.Fonts.Inter/Assets#Inter"),
                RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light
            };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            // Freeze theme/button transitions before input, so elapsed wall time cannot change pixels.
            foreach (var visual in window.GetVisualDescendants().Prepend(window).OfType<Animatable>()) visual.Transitions = null;
            var options = new CaptureOptions { Width = width, Height = 320, Theme = theme,
                RenderProfile = "avalonia-11.3.14-inter-no-transitions-v1",
                OutputDirectory = Environment.GetEnvironmentVariable("JCV_BUNDLE") ?? Path.Combine(".visual", "sample", Guid.NewGuid().ToString("N")) };
            try
            {
                await VisualCapture.CaptureAsync(window, "checkout/before-confirm", options);
                // Exercise actual Avalonia input rather than updating the captured model directly.
                confirm.Focus();
                window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Space, Avalonia.Input.RawInputModifiers.None);
                window.KeyReleaseQwerty(Avalonia.Input.PhysicalKey.Space, Avalonia.Input.RawInputModifiers.None);
                Assert.Equal("Order confirmed", status.Text);
                await VisualCapture.CaptureAsync(window, "checkout/confirmed", options);
            }
            finally { window.Close(); }
            return true;
        }, TestContext.Current.CancellationToken);
    }
}
