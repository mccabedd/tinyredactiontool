using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TinyRedaction.Desktop.Scrolling;

internal enum IncompleteChoice { Keep, ContinueManually, Discard }

// 3.5.3 (specs/02): when a scrolling capture stops before a verified end, the user decides: keep what was joined, carry
// on scrolling by hand from there, or throw it away. Continue is greyed out, with the reason, when the window is gone or
// the picture is at its size limit. Esc and closing the box keep the picture (nothing is lost by accident).
internal sealed class ScrollIncompleteWindow : Window
{
    internal static Func<ScrollResult, IncompleteChoice>? Answer { get; set; } // Checks answer instead of a person.
    internal static string? LastText { get; private set; }
    public IncompleteChoice Choice { get; private set; } = IncompleteChoice.Keep;

    public static IncompleteChoice Ask(ScrollResult result)
    {
        LastText = Text(result);
        if (Answer is { } answer) return answer(result);
        var box = new ScrollIncompleteWindow(result) { WindowStartupLocation = WindowStartupLocation.CenterScreen, Topmost = true };
        box.ShowDialog();
        return box.Choice;
    }

    internal static string Text(ScrollResult r)
    {
        var size = r.Height > 0 ? $"{r.Width} × {r.Height} pixels" : $"{r.CapturedExtent} pixels tall";
        return $"{ScrollResult.Describe(r.Status)}.\n{r.Reason}\n\nCaptured so far: {size}, {r.Joins} join{(r.Joins == 1 ? "" : "s")}.";
    }

    internal ScrollIncompleteWindow(ScrollResult result)
    {
        Title = "Scrolling capture incomplete"; SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        MinWidth = 360; MaxWidth = 560; FontFamily = new FontFamily("Segoe UI"); FontSize = 13;
        SetResourceReference(BackgroundProperty, "Background"); SetResourceReference(ForegroundProperty, "Foreground");
        var message = new StackPanel { Margin = new Thickness(20, 18, 24, 14) };
        message.Children.Add(new TextBlock { Name = "MessageText", Text = Text(result), TextWrapping = TextWrapping.Wrap, LineHeight = 19, MaxWidth = 500 });
        if (result.ContinueBlocked is { } why)
            message.Children.Add(new TextBlock { Name = "ContinueBlocked", Text = $"Continue manually is not available: {why}", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Opacity = 0.75, MaxWidth = 500 });
        Button Make(string label, IncompleteChoice choice, bool main = false)
        {
            var button = new Button { Content = label, MinWidth = 84, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(12, 5, 12, 5), IsDefault = main, Tag = choice, Name = choice.ToString() };
            if (main) { button.SetResourceReference(BackgroundProperty, "ToolSelected"); button.SetResourceReference(ForegroundProperty, "ToolSelectedText"); }
            button.Click += (_, _) => { Choice = choice; DialogResult = true; };
            return button;
        }
        var keep = Make("Keep", IncompleteChoice.Keep, main: true); keep.IsCancel = true;
        var resume = Make("Continue Manually", IncompleteChoice.ContinueManually);
        if (result.ContinueBlocked is { } blocked) { resume.IsEnabled = false; resume.ToolTip = blocked; ToolTipService.SetShowOnDisabled(resume, true); }
        var discard = Make("Discard", IncompleteChoice.Discard);
        var row = new DockPanel { Margin = new Thickness(12, 10, 12, 12), LastChildFill = false };
        discard.Margin = new Thickness(0); DockPanel.SetDock(discard, Dock.Left); row.Children.Add(discard);
        DockPanel.SetDock(keep, Dock.Right); row.Children.Add(keep);
        DockPanel.SetDock(resume, Dock.Right); row.Children.Add(resume);
        var footer = new Border { Child = row, BorderThickness = new Thickness(0, 1, 0, 0) };
        footer.SetResourceReference(Border.BackgroundProperty, "Surface"); footer.SetResourceReference(Border.BorderBrushProperty, "ChromeLine");
        var layout = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer); layout.Children.Add(message);
        Content = layout;
        Loaded += (_, _) => keep.Focus();
    }
}
