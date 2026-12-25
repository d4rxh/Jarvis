using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace Jarvis.Control;

/// <summary>The few pieces this window is made of: words, hairlines and one accent. No boxes, no icons, no panels.</summary>
static class Kit
{
    public static readonly Brush Ground = B(0x0D, 0x0F, 0x11), Ice = B(0xF1, 0xF6, 0xF9), Mist = B(0xA9, 0xB0, 0xB5), Faint = B(0x80, 0x88, 0x8E), Line = B(0x23, 0x28, 0x2C), Signal = B(0x80, 0xDB, 0xED), Amber = B(0xF5, 0xB8, 0x5C), Good = B(0x8C, 0xD6, 0xA8);
    public static readonly FontFamily Anek = new(new Uri("pack://application:,,,/"), "./#Anek Devanagari, ./#Anek, Segoe UI, Nirmala UI");
    static Brush B(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    public static TextBlock Text(string s, double size = 16, Brush? ink = null, FontWeight? w = null) => new() { Text = s, FontSize = size, Foreground = ink ?? Ice, FontWeight = w ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.42, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
    public static StackPanel Stack(params UIElement[] c) { var s = new StackPanel(); foreach (var x in c) s.Children.Add(x); return s; }
    public static T Gap<T>(this T e, double l = 0, double t = 0, double r = 0, double b = 0) where T : FrameworkElement { e.Margin = new(l, t, r, b); return e; }

    static readonly ControlTemplate Bare = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ButtonBase">
          <Border x:Name="b" Background="Transparent" BorderThickness="0,0,0,1" BorderBrush="Transparent" Padding="2,3"><ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"/></Border>
          <ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="BorderBrush" Value="#80DBED"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="b" Property="BorderBrush" Value="#80DBED"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value=".45"/></Trigger></ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    static readonly ControlTemplate Under = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Control">
          <Border x:Name="b" Background="Transparent" BorderThickness="0,0,0,1" BorderBrush="#4B5359"><ScrollViewer x:Name="PART_ContentHost" Margin="0,4"/></Border>
          <ControlTemplate.Triggers><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="b" Property="BorderBrush" Value="#80DBED"/></Trigger></ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    public static readonly Style Thin = (Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ScrollBar">
          <Setter Property="Width" Value="10"/><Setter Property="MinWidth" Value="10"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar"><Track x:Name="PART_Track" IsDirectionReversed="True"><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType="Thumb"><Border x:Name="t" Width="3" CornerRadius="1.5" Background="#3A4147"/><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="t" Property="Background" Value="#80DBED"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter>
        </Style>
        """);

    /// <summary>A word that does something.</summary>
    public static Button Do(string word, Func<Task> act, Brush? ink = null, double size = 16)
    {
        var b = new Button { Content = Text(word, size, ink ?? Signal), Template = Bare, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top }; AutomationProperties.SetName(b, word);
        b.Click += async (_, _) => { b.IsEnabled = false; try { await act(); } catch (Exception e) { Say?.Invoke(e.Message); } finally { b.IsEnabled = true; } }; return b;
    }
    public static Action<string>? Say;

    /// <summary>A choice written out as words; the chosen one is lit.</summary>
    public static StackPanel Pick(string name, (string Value, string Word)[] of, string now, Func<string, Task> set)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; AutomationProperties.SetName(p, name); var all = new List<(RadioButton B, TextBlock T)>(); var group = Guid.NewGuid().ToString("n");
        foreach (var (v, w) in of)
        {
            var t = Text(w, 16, v == now ? Signal : Faint); var b = new RadioButton { Content = t, Template = Bare, Cursor = Cursors.Hand, GroupName = group, IsChecked = v == now, Margin = new(18, 0, 0, 0) }; AutomationProperties.SetName(b, $"{name}: {w}"); all.Add((b, t)); p.Children.Add(b);
            b.Checked += async (_, _) => { foreach (var (x, y) in all) y.Foreground = x == b ? Signal : Faint; try { await set(v); } catch (Exception e) { Say?.Invoke(e.Message); } };
        }
        return p;
    }
    public static StackPanel Switch(string name, bool on, Func<string, Task> set) => Pick(name, [("true", "On"), ("false", "Off")], on ? "true" : "false", set);

    public static FrameworkElement Field(string name, string now, Func<string, Task> set, double width = 260, bool secret = false)
    {
        // An empty line doesn't look like something to type in, so it says so.
        var box = Box(name, now, set, width, secret); var hint = Text(secret ? "Paste here" : "Type here", 16, Faint); hint.HorizontalAlignment = secret ? HorizontalAlignment.Left : HorizontalAlignment.Right; hint.VerticalAlignment = VerticalAlignment.Center; hint.Margin = new(2, 0, 2, 0); hint.IsHitTestVisible = false;
        void Look() => hint.Visibility = (box is PasswordBox p ? p.Password.Length : ((TextBox)box).Text.Length) == 0 && !box.IsKeyboardFocusWithin ? Visibility.Visible : Visibility.Collapsed; if (box is PasswordBox q) q.PasswordChanged += (_, _) => Look(); else ((TextBox)box).TextChanged += (_, _) => Look(); box.IsKeyboardFocusWithinChanged += (_, _) => Look(); Look();
        return new Grid { Width = width, HorizontalAlignment = HorizontalAlignment.Right, Children = { box, hint } };
    }
    static System.Windows.Controls.Control Box(string name, string now, Func<string, Task> set, double width, bool secret = false)
    {
        void Style(System.Windows.Controls.Control c) { c.Template = Under; c.Foreground = Ice; c.Background = Brushes.Transparent; c.FontSize = 16; c.Width = width; c.HorizontalAlignment = HorizontalAlignment.Right; c.FontFamily = Anek; AutomationProperties.SetName(c, name); }
        if (secret) { var p = new PasswordBox { CaretBrush = Signal }; Style(p); var saving = false; async Task Go() { if (saving || p.Password.Length == 0) return; saving = true; var v = p.Password; p.Clear(); try { await set(v); } catch (Exception x) { Say?.Invoke(x.Message); } finally { saving = false; } } p.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = Go(); }; p.LostKeyboardFocus += (_, _) => _ = Go(); return p; }
        var t = new TextBox { Text = now, CaretBrush = Signal, TextAlignment = TextAlignment.Right }; Style(t); var was = now; async void Save() { if (t.Text.Trim() == was) return; try { await set(t.Text.Trim()); was = t.Text.Trim(); Say?.Invoke("Saved."); } catch (Exception x) { Say?.Invoke(x.Message); } } t.LostKeyboardFocus += (_, _) => Save(); t.KeyDown += (_, e) => { if (e.Key == Key.Enter) Save(); }; return t;
    }

    /// <summary>A long list to choose from, with a box to narrow it down.</summary>
    public static void Offer(StackPanel at, (string Value, string Word)[] of, string? now, Func<string, Task> set)
    {
        at.Children.Clear(); var rows = new StackPanel(); void Show(string q) { rows.Children.Clear(); foreach (var (v, w) in of.Where(x => x.Word.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(200)) rows.Children.Add(Do(w, () => set(v), v == now ? Signal : Mist, 15)); if (rows.Children.Count == 0) rows.Children.Add(Text("Nothing matches.", 15, Faint)); }
        if (of.Length > 12) { var f = (TextBox)Box("Narrow the list", "", _ => Task.CompletedTask, 300); f.TextAlignment = TextAlignment.Left; f.HorizontalAlignment = HorizontalAlignment.Left; f.TextChanged += (_, _) => Show(f.Text.Trim()); at.Children.Add(Text("Type part of a name to narrow the list.", 14.5, Mist).Gap(t: 8)); at.Children.Add(f); }
        var s = new ScrollViewer { Content = rows, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(0, 8, 0, 8), Focusable = false }; s.Resources.Add(typeof(ScrollBar), Thin); at.Children.Add(s); Show("");
    }

    /// <summary>One setting: what it is, what it means, and the control, on a shared baseline.</summary>
    public static FrameworkElement Row(string title, string? about, UIElement? right, Brush? tone = null)
    {
        var g = new Grid { Margin = new(0, 0, 0, 0) }; g.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); var l = Stack(Text(title, 17, tone ?? Ice)); if (about is { Length: > 0 }) l.Children.Add(Text(about, 14.5, Mist).Gap(t: 1)); l.Margin = new(0, 13, 36, 13); g.Children.Add(l);
        if (right != null) { if (right is FrameworkElement f) { f.VerticalAlignment = VerticalAlignment.Top; f.Margin = new(0, right is TextBlock ? 13 : 10, 0, 10); } Grid.SetColumn(right, 1); g.Children.Add(right); }
        return new Border { Child = g, BorderBrush = Line, BorderThickness = new(0, 0, 0, 1) };
    }
    public static TextBlock Head(string s) => Text(s, 23, Ice, FontWeights.Medium).Gap(t: 30, b: 6);
}
