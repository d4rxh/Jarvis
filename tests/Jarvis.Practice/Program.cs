using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Jarvis.Practice;

/// <summary>A harmless window with every situation the hands must handle. Used only by the control tests.</summary>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        var log = new TextBlock { Text = "nothing pressed" }; var p = new StackPanel { Margin = new Thickness(24) };
        Button B(string name, Action act) { var b = new Button { Content = name, Width = 220, Height = 30, Margin = new Thickness(0, 3, 0, 3), HorizontalAlignment = HorizontalAlignment.Left }; b.Click += (_, _) => act(); p.Children.Add(b); return b; }
        B("Export settings", () => log.Text = "export settings pressed"); B("Render queue", () => log.Text = "render queue pressed");
        B("Duplicate", () => log.Text = "duplicate one"); B("Duplicate", () => log.Text = "duplicate two"); B("Does nothing", () => { });
        var off = B("Disabled action", () => log.Text = "must never happen"); off.IsEnabled = false;
        p.Children.Add(new CheckBox { Content = "Hardware encoding", Margin = new Thickness(0, 6, 0, 6) });
        var field = new TextBox { Width = 320, Height = 26, HorizontalAlignment = HorizontalAlignment.Left }; AutomationProperties.SetName(field, "Video title"); p.Children.Add(field);
        var secret = new PasswordBox { Width = 320, Height = 26, Margin = new Thickness(0, 6, 0, 6), HorizontalAlignment = HorizontalAlignment.Left }; AutomationProperties.SetName(secret, "Account password"); p.Children.Add(secret);
        // Drawn text with no accessible button behind it: only text recognition can find this one.
        var drawn = new Border { Background = Brushes.White, Width = 260, Height = 46, HorizontalAlignment = HorizontalAlignment.Left, Child = new Painted() }; drawn.MouseLeftButtonUp += (_, _) => log.Text = "painted pressed"; p.Children.Add(drawn);
        p.Children.Add(log);
        var w = new Window { Title = "JARVIS practice window", Width = 460, Height = 520, Left = 60, Top = 60, Content = p, Topmost = false };
        var t = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) }; t.Tick += (_, _) => w.Close(); t.Start();
        new Application().Run(w);
    }

    sealed class Painted : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc) => dc.DrawText(new FormattedText("Upload footage", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 24, Brushes.Black, 1), new(10, 6));
    }
}
