using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Jc.Visual.Avalonia;
using Xunit;

namespace Avalonia.Sample;

/// <summary>Opt-in screens for the interactive baseline walkthrough.</summary>
public sealed class ReviewDemoTests
{
    [Fact]
    public async Task Capture_review_demo()
    {
        var scenario = Environment.GetEnvironmentVariable("JCV_DEMO_SCENARIO");
        if (scenario is null) return;
        Assert.Contains(scenario, new[] { "initial", "updated", "regression", "error" });
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(SampleApp).Assembly);
        await session.Dispatch(async () =>
        {
            var window = new Window
            {
                Width = 800, Height = 460, Background = Brush.Parse("#f1f5f4"),
                RequestedThemeVariant = ThemeVariant.Light,
                FontFamily = new FontFamily("avares://Avalonia.Fonts.Inter/Assets#Inter")
            };
            var options = new CaptureOptions
            {
                Width = 800, Height = 460, Theme = "light", Culture = "en-GB", Suite = "review-demo",
                RenderProfile = "avalonia-11.3.14-inter-review-demo-v1"
            };
            try
            {
                window.Content = Card("Your order", "CHECKOUT / 01", [
                    Text("Everyday notebook", 23, "#203c36", FontWeight.SemiBold),
                    Text("Forest green · A5 · 1 item", 15, "#52645d"),
                    new Border { Height = 1, Background = Brush.Parse("#d9e3df"), Margin = new(0, 8) },
                    Text("Order total                                      £24.00", 20, "#203c36", FontWeight.SemiBold),
                    Text("Delivery and taxes included", 14, "#52645d")
                ]);
                window.Show();
                await VisualCapture.CaptureAsync(window, "checkout/order-summary", options);

                bool refreshed = scenario != "initial", broken = scenario == "regression";
                var pay = new Button
                {
                    Content = broken ? "Pay £240.00" : refreshed ? "Pay securely · £24.00" : "Confirm order · £24.00",
                    Background = Brush.Parse(broken ? "#b12b35" : refreshed ? "#086657" : "#245fa6"),
                    Foreground = Brushes.White, FontSize = 18, FontWeight = FontWeight.SemiBold,
                    Padding = new(24, 14), CornerRadius = new(6), MinWidth = 360
                };
                window.Content = Card("Ready when you are", "CHECKOUT / 02", [
                    Text("Everyday notebook · £24.00", 20, "#203c36", FontWeight.SemiBold),
                    Text("Your order is ready. Review the total before continuing.", 15, "#52645d"),
                    pay,
                    Text(refreshed ? "Encrypted checkout · No extra fees" : "Delivery and taxes included", 14, "#52645d")
                ]);
                await VisualCapture.CaptureAsync(window, "checkout/payment", options);
                Assert.False(scenario == "error", "Intentional demo failure after capture: error runs cannot be approved.");
            }
            finally { window.Close(); }
            return true;
        }, TestContext.Current.CancellationToken);
    }

    private static TextBlock Text(string text, double size, string color, FontWeight? weight = null) =>
        new() { Text = text, FontSize = size, Foreground = Brush.Parse(color), FontWeight = weight ?? FontWeight.Normal };

    private static Border Card(string title, string eyebrow, Control[] content)
    {
        var body = new StackPanel { Spacing = 17 };
        body.Children.AddRange(content);
        return new Border
        {
            Background = Brushes.White, BorderBrush = Brush.Parse("#d9e3df"), BorderThickness = new(1),
            CornerRadius = new(12), Margin = new(42), Padding = new(30),
            Child = new StackPanel
            {
                Spacing = 15,
                Children = { Text(eyebrow, 12, "#086657", FontWeight.SemiBold), Text(title, 29, "#203c36", FontWeight.SemiBold), body }
            }
        };
    }
}
