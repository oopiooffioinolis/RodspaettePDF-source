using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Rodspaette.App;

/// <summary>
/// Settings → Performance optimization… (4.02): the parts of the app that use the most memory, and the ones that slow
/// it most, heaviest first, each with a switch. Off turns the part off, or makes it lighter. A part that is in both
/// lists has its switch in both (they move together). Every change takes effect at once.
/// </summary>
public static class PerformanceDialog
{
    private sealed record Row(string Name, string Note, int Weight, Func<PerfSettings, bool> Get, Action<PerfSettings, bool> Set);

    private static readonly Row[] Memory =
    {
        new("Look up, once opened", "Its Edge engine, typically 150–300 MB; let go 3 min after Look up closes", 5, p => p.LookUp, (p, v) => p.LookUp = v),
        new("Files in the active group", "Each held whole. Off: only the files on screen stay loaded", 4, p => p.LoadWholeGroup, (p, v) => p.LoadWholeGroup = v),
        new("Text kept after a search", "About 200 KB a page, about 140 MB for a 700-page book", 4, p => p.KeepPageText, (p, v) => p.KeepPageText = v),
        new("Pages on screen", "About 8 MB a page, 20–30 MB zoomed in. Off: lighter, less sharp", 2, p => p.SharpPages, (p, v) => p.SharpPages = v),
        new("Saving", "On: the whole file is written anew. Off: only the changes are added", 2, p => p.FullRewriteSave, (p, v) => p.FullRewriteSave = v),
        new("Page scrubber", "A few MB of page pictures", 1, p => p.Scrubber, (p, v) => p.Scrubber = v),
        new("Peek and fly-through", "Under 1 MB; they use the scrubber's pictures", 1, p => p.Peek && p.FlyThrough, (p, v) => { p.Peek = v; p.FlyThrough = v; }),
        new("Reading band", "None", 0, p => p.ReadingBand, (p, v) => p.ReadingBand = v),
    };

    private static readonly Row[] Speed =
    {
        new("Autosave on big files", "Off: files over 50 MB are saved only when asked", 5, p => p.AutosaveBigFiles, (p, v) => p.AutosaveBigFiles = v),
        new("Recognising text (OCR)", "Heavy, but only while it runs", 4, p => p.Ocr, (p, v) => p.Ocr = v),
        new("First search in a big book", "Seconds of background work. Off: over 300 pages, search waits for Enter", 3, p => p.LiveSearchBigBooks, (p, v) => p.LiveSearchBigBooks = v),
        new("Opening Look up", "The Edge engine starts the first time", 3, p => p.LookUp, (p, v) => p.LookUp = v),
        new("Heavy pages zoomed in", "Plus a pass over every pixel in dark or green mode. Off: less sharp", 2, p => p.SharpZoom, (p, v) => p.SharpZoom = v),
        new("Fly-through jumps", "About half a second per long jump, by design", 1, p => p.FlyThrough, (p, v) => p.FlyThrough = v),
        new("Page scrubber, peek", "Small pictures and one look for markup, in the background", 1, p => p.Scrubber && p.Peek, (p, v) => { p.Scrubber = v; p.Peek = v; }),
        new("Reading band", "None", 0, p => p.ReadingBand, (p, v) => p.ReadingBand = v),
    };

    public static void Show(Window owner, AppSettings s, Action changed)
    {
        var w = Dialogs.MakeWindow(owner, 780);
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = "Performance optimization", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.GetBrush("Text"), Margin = new Thickness(0, 0, 0, 4) });
        stack.Children.Add(new TextBlock { Text = "Heaviest first. Off turns a part off, or makes it lighter.", FontSize = 12.5, Foreground = Theme.GetBrush("Muted"), Margin = new Thickness(0, 0, 0, 14) });

        var switches = new List<(ToggleButton Toggle, Row Row)>();
        void Sync() { foreach (var (t, r) in switches) t.IsChecked = r.Get(s.Perf); }

        var cols = new Grid();
        cols.ColumnDefinitions.Add(new ColumnDefinition());
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        cols.ColumnDefinitions.Add(new ColumnDefinition());
        var mem = List("Memory", Memory, s, switches, Sync, changed);
        var spd = List("Slows the app", Speed, s, switches, Sync, changed);
        Grid.SetColumn(spd, 2);
        cols.Children.Add(mem);
        cols.Children.Add(spd);
        stack.Children.Add(cols);

        // ---- buttons
        var row = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
        var reset = new Button { Content = "Reset", MinWidth = 84 };
        reset.SetResourceReference(FrameworkElement.StyleProperty, "PlainButton");
        reset.Click += (_, _) => { s.Perf = new PerfSettings(); s.Save(); Sync(); changed(); };
        var done = new Button { Content = "Done", MinWidth = 84 };
        done.SetResourceReference(FrameworkElement.StyleProperty, "AccentButton");
        done.Click += (_, _) => w.Close();
        DockPanel.SetDock(done, Dock.Right);
        row.Children.Add(done);
        row.Children.Add(reset);
        stack.Children.Add(row);

        Sync();
        w.Content = Dialogs.Card(stack);
        w.KeyDown += (_, e) => { if (e.Key is Key.Escape or Key.Enter) w.Close(); };
        w.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { w.DragMove(); } catch { } };
        w.ShowDialog();
        s.Save();
    }

    /// <summary>One of the two lists: a card with a row per part, heaviest first.</summary>
    private static Border List(string title, Row[] rows, AppSettings s, List<(ToggleButton, Row)> switches, Action sync, Action changed)
    {
        var list = new StackPanel();
        list.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.GetBrush("Text"), Margin = new Thickness(0, 0, 0, 6) });
        for (int i = 0; i < rows.Length; i++)
        {
            var r = rows[i];
            var line = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };
            var toggle = new ToggleButton { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), ToolTip = r.Name };
            toggle.SetResourceReference(FrameworkElement.StyleProperty, "Switch");
            toggle.Click += (_, _) =>
            {
                r.Set(s.Perf, toggle.IsChecked == true);
                s.Save();
                sync();
                changed();
            };
            switches.Add((toggle, r));
            DockPanel.SetDock(toggle, Dock.Right);
            line.Children.Add(toggle);
            // how heavy it is: five little bars
            var bars = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            for (int b = 0; b < 5; b++)
                bars.Children.Add(new Border { Width = 9, Height = 5, Margin = new Thickness(0, 0, 2, 0), CornerRadius = new CornerRadius(1.5), Background = Theme.GetBrush(b < r.Weight ? "Muted" : "Seg") });
            DockPanel.SetDock(bars, Dock.Right);
            line.Children.Add(bars);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = r.Name, FontSize = 13, Foreground = Theme.GetBrush("Text"), TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = r.Note, FontSize = 11.5, Foreground = Theme.GetBrush("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
            line.Children.Add(text);
            if (i > 0) list.Children.Add(new Border { Height = 1, Background = Theme.GetBrush("Hair") });
            list.Children.Add(line);
        }
        return new Border
        {
            CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(14, 10, 12, 8),
            BorderBrush = Theme.GetBrush("Hair"), Background = Theme.GetBrush("Card"), Child = list,
        };
    }
}
