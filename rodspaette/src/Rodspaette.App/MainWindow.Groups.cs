using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Rodspaette.App;

/// <summary>A group's first row in the tabs list: its colour, its name, how many of its files are open, and a button that
/// closes them all. The group's box starts here.</summary>
public sealed class GroupHead
{
    public required DocGroup Group { get; init; }
    public int Open { get; init; }
    /// <summary>Folded up (the switch beside OPEN TABS, and it isn't the active group): the rows it holds, out of sight.</summary>
    public List<object>? Hidden { get; init; }
    public string Name => Group.Name;
    public Brush Dot => MainWindow.GroupBrush(Group.Color, 0xFF);
    public string Count => Open >= Group.Files.Count ? $"{Open}" : $"{Open} of {Group.Files.Count}";
    public Visibility FoldedVisibility => Hidden != null ? Visibility.Visible : Visibility.Collapsed;
    public string NameTip => Hidden != null ? "Make it the active group (its files load, and unfold)" : "Rename, colour, close or ungroup (drag the row to move the group)";
}

/// <summary>A group's last row: a strip that closes its box. A file let go above it joins the group; below it, it doesn't.</summary>
public sealed class GroupEnd
{
    public required DocGroup Group { get; init; }
}

/// <summary>A group in Open group's drop-down.</summary>
public sealed class GroupItem
{
    public required DocGroup Group { get; init; }
    public required int Open { get; init; }
    public string Name => Group.Name;
    public Brush Dot => MainWindow.GroupBrush(Group.Color, 0xFF);
    public string Detail => (Group.Files.Count == 1 ? "1 file" : $"{Group.Files.Count} files")
        + (Open == 0 ? "" : Open >= Group.Files.Count ? " · open" : $" · {Open} open");
}

// Groups of files (since 3.07). A group has a name, a colour and a list of files, and is kept between sessions. In the
// tabs list its open files sit together in a box filled with its colour, under a row with its name: drag files into
// the box, out of it, or into another group's box. Right-click a file for New group…; click a group's name for its
// menu (rename, colour, close, ungroup); its × closes all its files at once. Open group, beside Open file, lists the
// groups and opens all of one's files at once. The two files of a pair (split view) are always in the same group,
// and a group remembers its pairs: opened again, they're side by side again (since 3.08).
public partial class MainWindow
{
    /// <summary>The colours a group can have (its box is a pale fill of it).</summary>
    public static readonly string[] GroupPalette = { "#F5B841", "#F0806A", "#E879A6", "#A78BFA", "#60A5FA", "#34C3B0", "#7CC66B", "#A0A4AB" };

    private const double BoxOut = 5;          // the box reaches this far beyond the rows, left and right
    private const double BoxTopInset = 4;     // its top: this far down the first row (which has a 6 px gap above it)
    private const double BoxBottomInset = 6;  // its bottom: this far down the last row (a 10 px strip)

    public static Brush GroupBrush(string hex, byte alpha)
    {
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(hex); }
        catch { c = Color.FromRgb(0xA0, 0xA4, 0xAB); }
        var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The group <paramref name="tab"/>'s file is in (a file is in one group at most).</summary>
    private DocGroup? GroupOf(DocumentTab tab) => _s.Groups.FirstOrDefault(g => g.Has(tab.FilePath));

    /// <summary>The group a row of the tabs list sits in: a file's, or a pair's (its left file's, else its right file's).</summary>
    private DocGroup? UnitGroup(object unit) => unit switch
    {
        DocumentTab t => GroupOf(t),
        SplitPair p => GroupOf(p.Left) ?? GroupOf(p.Right),
        _ => null,
    };

    /// <summary>The group whose box holds place <paramref name="index"/> of the list <paramref name="units"/>: the one
    /// whose first row is the nearest group row above it (if the nearest is a last row, it's below that box).</summary>
    private static DocGroup? GroupAt(List<object> units, int index)
    {
        for (int i = Math.Min(index, units.Count) - 1; i >= 0; i--)
        {
            if (units[i] is GroupEnd) return null;
            if (units[i] is GroupHead h) return h.Group;
        }
        return null;
    }

    /// <summary>Puts <paramref name="tab"/>'s file in <paramref name="group"/> (null: in none). A group left with no files at
    /// all goes away.</summary>
    private void SetGroup(DocumentTab tab, DocGroup? group)
    {
        var old = GroupOf(tab);
        if (old == group) return;
        if (old != null)
        {
            old.Files.RemoveAll(f => SamePath(f, tab.FilePath));
            if (old.Files.Count == 0) _s.Groups.Remove(old);
        }
        if (group != null && _s.Groups.Contains(group)) group.Files.Add(tab.FilePath);
        _s.Save();
    }

    /// <summary>A file renamed, or saved under another name, stays in its group (a group keeps its files by path).</summary>
    private void FileMoved(string from, string to)
    {
        if (SamePath(from, to) || !_s.Groups.Any(g => g.Has(from))) return;
        foreach (var g in _s.Groups) g.Files.RemoveAll(f => SamePath(f, to));   // (a file is in one group at most)
        foreach (var g in _s.Groups)
            for (int i = 0; i < g.Files.Count; i++)
                if (SamePath(g.Files[i], from)) g.Files[i] = to;
        _s.Groups.RemoveAll(g => g.Files.Count == 0);
        _s.Save();
    }

    /// <summary>Puts the file of <paramref name="tab"/>'s row in <paramref name="group"/>: both files, if it's one half of a pair
    /// (a pair's two files are in the same group).</summary>
    private void SetRowGroup(DocumentTab tab, DocGroup? group)
    {
        SetGroup(tab, group);
        if (PairOf(tab) is { } p) SetGroup(p.Other(tab), group);
    }

    /// <summary>Notes which of the group's files are side by side, for Open group: its pairs now, and the ones it noted
    /// before that nothing has undone since (their files still closed, or one closed and the other on its own). Done
    /// before one of its files closes, when it opens again, and when the app closes.</summary>
    private void RememberPairs(DocGroup g)
    {
        bool Open(string f) => _tabs.Any(t => SamePath(t.FilePath, f));
        bool Paired(string f) => _pairs.Any(p => SamePath(p.Left.FilePath, f) || SamePath(p.Right.FilePath, f));
        var now = _pairs.Where(p => g.Has(p.Left.FilePath) && g.Has(p.Right.FilePath))
            .Select(p => new[] { p.Left.FilePath, p.Right.FilePath });
        var kept = g.Pairs.Where(p => p is [var l, var r] && g.Has(l) && g.Has(r) && !Paired(l) && !Paired(r) && !(Open(l) && Open(r)));
        g.Pairs = now.Concat(kept).ToList();
    }

    /// <summary>Each group's list of files follows the tabs list: its open files in the order shown, then its closed ones.</summary>
    private void SyncGroupOrder()
    {
        foreach (var g in _s.Groups)
        {
            var open = _tabs.Where(t => g.Has(t.FilePath)).Select(t => t.FilePath).ToList();
            var closed = g.Files.Where(f => !open.Any(o => SamePath(o, f))).ToList();
            g.Files = open.Concat(closed).ToList();
        }
        _s.Save();
    }

    // ---------------------------------------------------------------- the boxes

    private readonly Dictionary<DocGroup, Border> _boxes = new();
    private bool _boxesFollow, _boxesQueued;

    /// <summary>The boxes go where the rows are as soon as the rows have been laid out, before they are drawn (so a box
    /// never shows where its rows were a moment ago).</summary>
    private void QueueGroupBoxes()
    {
        if (_boxesQueued) return;
        _boxesQueued = true;
        TabsList.LayoutUpdated += BoxesAfterLayout;
        TabsList.InvalidateArrange();   // (a layout pass even if nothing else changed)
    }

    private void BoxesAfterLayout(object? sender, EventArgs e)
    {
        TabsList.LayoutUpdated -= BoxesAfterLayout;
        _boxesQueued = false;
        PlaceGroupBoxes();
    }

    /// <summary>Each group's box, behind its rows: from its first row to its last, wherever those rows are now (mid-drag,
    /// where they are gliding, so the box stretches to take a file in and shrinks as one leaves).</summary>
    private void PlaceGroupBoxes()
    {
        if (!TabsList.IsVisible) return;   // (placed again when the list shows)
        var seen = new HashSet<DocGroup>();
        int n = TabsList.Items.Count;
        for (int i = 0; i < n; i++)
        {
            if (TabsList.Items[i] is not GroupHead head) continue;
            int end = i + 1;
            while (end < n && TabsList.Items[end] is not GroupEnd) end++;
            if (end >= n) break;
            var g = head.Group;
            seen.Add(g);
            if (TabsList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement first &&
                TabsList.ItemContainerGenerator.ContainerFromIndex(end) is FrameworkElement last)
            {
                if (!_boxes.TryGetValue(g, out var box))
                {
                    box = new Border { CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), IsHitTestVisible = false };
                    _boxes[g] = box;
                    GroupBoxes.Children.Add(box);
                    box.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, GlideTime));   // a new group's box fades in
                }
                if (box.Tag as string != g.Color)
                {
                    box.Tag = g.Color;
                    box.Background = GroupBrush(g.Color, 0x30);
                    box.BorderBrush = GroupBrush(g.Color, 0x80);
                }
                double top = first.TranslatePoint(new Point(0, BoxTopInset), GroupBoxes).Y;
                double bottom = last.TranslatePoint(new Point(0, BoxBottomInset), GroupBoxes).Y;
                Canvas.SetLeft(box, -BoxOut);
                Canvas.SetTop(box, top);
                box.Width = TabsList.ActualWidth + 2 * BoxOut;
                box.Height = Math.Max(0, bottom - top);
            }
            i = end;
        }
        foreach (var g in _boxes.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            GroupBoxes.Children.Remove(_boxes[g]);
            _boxes.Remove(g);
        }
    }

    /// <summary>While a tab is dragged (and lands), the boxes are redrawn every frame, following the rows.</summary>
    private void FollowRowsWithBoxes(bool on)
    {
        if (on == _boxesFollow) return;
        _boxesFollow = on;
        if (on) CompositionTarget.Rendering += FollowFrame;
        else { CompositionTarget.Rendering -= FollowFrame; QueueGroupBoxes(); }
    }

    private void FollowFrame(object? sender, EventArgs e) => PlaceGroupBoxes();

    // ---------------------------------------------------------------- menus in the tabs list

    private void InitGroups()
    {
        TabsList.MouseRightButtonUp += (_, e) =>
        {
            if (_drag != null) return;
            var src = e.OriginalSource as DependencyObject;
            if (RowAt(src) is { } row)
            {
                e.Handled = true;
                _listKeys = true;
                // one of several picked files: what can be done to them all; another file: the picking ends
                if (_selected.Count > 1 && _selected.Contains(row.Tab)) SelectionMenu();
                else { ClearSelection(); FileMenu(row.Tab); }
            }
            else if (HeadAt(src) is { } head) { e.Handled = true; GroupMenu(head.Group); }
        };
        OpenGroupMenu.Closed += (_, _) => OpenGroupToggle.IsChecked = false;
        TabsList.SizeChanged += (_, _) => QueueGroupBoxes();
        TabsList.IsVisibleChanged += (_, e) => { if (e.NewValue is true) QueueGroupBoxes(); };
    }

    /// <summary>Rebuilds the tabs list after a change to the groups, the rows gliding to their new places (a new group's
    /// box opens up around its file, an ungrouped one closes up).</summary>
    private void GlideTabRows()
    {
        if (_drag != null || !TabsList.IsVisible) { RefreshTabs(); return; }
        var now = RowsAtRest(null);
        double height = TabsList.ActualHeight + TabsList.Margin.Bottom;
        BuildTabRows();
        GlideRowsFrom(now, height);
    }

    private static GroupHead? HeadAt(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is FrameworkElement { DataContext: GroupHead h }) return h;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    /// <summary>Right-click on a file in the tabs list: start a group with it, move it to another group, or take it out (a
    /// pair: both its files).</summary>
    private void FileMenu(DocumentTab tab)
    {
        var m = new PopupMenu();
        var g = GroupOf(tab);
        m.Item("New group…", null, () => NewGroup(new[] { tab }), Icons.Folder);
        foreach (var other in _s.Groups.Where(x => x != g).Take(8))
            m.Item($"Move to “{other.Name}”", null, () => MoveToGroup(tab, other), dot: GroupBrush(other.Color, 0xFF));
        if (g != null) m.Item($"Take out of “{g.Name}”", null, () => MoveToGroup(tab, null));
        m.Separator();
        if (_s.Perf.Ocr)
            m.Item(_recognising.Contains(tab) ? "Recognising text…" : "Recognise text", null, async () => await RecogniseText(tab), Icons.Ocr,
                   enabled: !_recognising.Contains(tab));
        m.Item("Close tab", Shortcuts.Text("closetab"), async () => await CloseTab(tab), Icons.Close);
        m.Open(TabsList);
    }

    /// <summary>A group's menu (click its name, or right-click its row): rename, colour, close all its files, ungroup.</summary>
    private void GroupMenu(DocGroup g)
    {
        var m = new PopupMenu();
        m.Item("Rename…", null, () => RenameGroup(g), Icons.Edit);
        m.SwatchRow(Icons.Folder, "Colour of the group", GroupPalette, g.Color, hex => SetGroupColour(g, hex));
        m.Item("Other colour…", null, () => PickGroupColour(g), dot: GroupBrush(g.Color, 0xFF));
        m.Separator();
        m.Item("Close group", null, async () => await CloseGroup(g), Icons.Close);
        m.Item("Ungroup", null, () => Ungroup(g), Icons.Tabs);
        m.Open(TabsList);
    }

    /// <summary>A group's name: its menu, or, folded up, it becomes the active group.</summary>
    private void GroupName_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GroupHead head) return;
        _listKeys = true;
        if (head.Hidden != null) ShowGroup(head.Group);
        else GroupMenu(head.Group);
    }

    private void GroupColour_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GroupHead head) return;
        var m = new PopupMenu();
        m.SwatchRow(Icons.Folder, "Colour of the group", GroupPalette, head.Group.Color, hex => SetGroupColour(head.Group, hex));
        m.Item("Other colour…", null, () => PickGroupColour(head.Group), dot: GroupBrush(head.Group.Color, 0xFF));
        m.Open(TabsList);
    }

    private async void GroupClose_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is GroupHead head) await CloseGroup(head.Group);
    }

    // ---------------------------------------------------------------- what can be done to a group

    /// <summary>A new group, named by the user, with these files in it (out of any group they were in; a pair's other
    /// file too).</summary>
    private void NewGroup(IReadOnlyCollection<DocumentTab> files)
    {
        if (files.Count == 0) return;
        var name = Dialogs.Input(this, "New group", $"Group {_s.Groups.Count + 1}", "Create");
        if (string.IsNullOrWhiteSpace(name)) return;
        var used = new HashSet<string>(_s.Groups.Select(x => x.Color), StringComparer.OrdinalIgnoreCase);
        var colour = GroupPalette.FirstOrDefault(c => !used.Contains(c)) ?? GroupPalette[_s.Groups.Count % GroupPalette.Length];
        var g = new DocGroup { Name = name.Trim(), Color = colour };
        _s.Groups.Add(g);
        foreach (var t in files) SetRowGroup(t, g);
        GlideTabRows();
        SyncGroupOrder();
        ShowToast("Drag other files into its box to add them");
    }

    private void MoveToGroup(DocumentTab tab, DocGroup? g)
    {
        SetRowGroup(tab, g);
        GlideTabRows();   // (the file goes to the group's others, where the group's first file is)
        SyncGroupOrder();
    }

    private void RenameGroup(DocGroup g)
    {
        var name = Dialogs.Input(this, "Rename group", g.Name, "Rename");
        if (string.IsNullOrWhiteSpace(name)) return;
        g.Name = name.Trim();
        _s.Save();
        BuildTabRows();
    }

    private void SetGroupColour(DocGroup g, string hex)
    {
        g.Color = hex;
        _s.Save();
        BuildTabRows();
    }

    /// <summary>Any colour at all: a hex code (#3A8FD9) or a colour's name (teal).</summary>
    private void PickGroupColour(DocGroup g)
    {
        var text = Dialogs.Input(this, "Colour of the group (hex code or name)", g.Color, "Set");
        if (string.IsNullOrWhiteSpace(text)) return;
        text = text.Trim();
        if (text.Length == 6 && text.All(Uri.IsHexDigit)) text = "#" + text;
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(text); }
        catch { Dialogs.Info(this, "That isn't a colour", "Type a hex code such as #3A8FD9, or a colour's name such as teal."); return; }
        SetGroupColour(g, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
    }

    /// <summary>Closes all the group's open files (stopping if one with unsaved changes is kept open). The group stays,
    /// for Open group.</summary>
    private async Task CloseGroup(DocGroup g)
    {
        foreach (var t in _tabs.Where(t => GroupOf(t) == g).ToList())
            if (!await CloseTab(t)) return;
        ShowToast($"“{g.Name}” closed. Open group brings it back");
    }

    /// <summary>The group goes; its files stay open, in no group. (Asks first if some of its files aren't open, since they
    /// would no longer be in a group either.)</summary>
    private void Ungroup(DocGroup g)
    {
        int closed = g.Files.Count(f => !_tabs.Any(t => SamePath(t.FilePath, f)));
        if (closed > 0 && Dialogs.Ask(this, $"Ungroup “{g.Name}”?",
                closed == 1 ? "Its file that isn't open will no longer be in a group either." : $"Its {closed} files that aren't open will no longer be in a group either.",
                "Ungroup", "Cancel") != 0) return;
        _s.Groups.Remove(g);
        _s.Save();
        GlideTabRows();
    }

    /// <summary>Opens all the group's files (the ones still there), the ones that were side by side side by side again,
    /// and shows its first.</summary>
    private async Task OpenGroup(DocGroup g)
    {
        RememberPairs(g);   // (lets go of pairs undone since)
        var missing = g.Files.Where(f => !File.Exists(f)).ToList();
        var paths = g.Files.Where(File.Exists).ToList();
        if (paths.Count == 0)
        {
            Dialogs.Info(this, $"“{g.Name}” has no files to open", missing.Count > 0 ? "Its files have been moved or deleted." : "It's empty.");
            return;
        }
        await OpenFilesAsync(paths);
        bool paired = false;
        foreach (var p in g.Pairs)
        {
            if (p is not [var lp, var rp]) continue;
            var l = _tabs.FirstOrDefault(t => SamePath(t.FilePath, lp));
            var r = _tabs.FirstOrDefault(t => SamePath(t.FilePath, rp));
            if (l == null || r == null || l == r || PairOf(l) != null || PairOf(r) != null) continue;
            _pairs.Add(new SplitPair(l, r));
            paired = true;
        }
        if (_tabs.FirstOrDefault(t => GroupOf(t) == g) is { } first)
        {
            _pairsComingBack = paired;   // (the halves open at their page, as the files do)
            try { Activate(first); }     // (a pair: both, side by side)
            finally { _pairsComingBack = false; }
        }
        else RefreshTabs();
        _taskbar.Reorder(_tabs);
        if (missing.Count > 0) ShowToast(missing.Count == 1 ? "1 of the group's files wasn't found" : $"{missing.Count} of the group's files weren't found");
    }

    // ---------------------------------------------------------------- Open group (beside Open file)

    /// <summary>Open group: a drop-down as wide as Open file and Open group together, hanging from Open group.</summary>
    private void OpenGroupToggle_Click(object sender, RoutedEventArgs e)
    {
        RefreshGroupList();
        OpenGroupDrop.Width = OpenButtons.ActualWidth;
        OpenGroupMenu.IsOpen = true;
        OpenGroupToggle.IsChecked = true;
    }

    /// <summary>The top of the drop-down is Open group drawn again (so the two are one shape): clicking it closes it.</summary>
    private void OpenGroupTab_Click(object sender, MouseButtonEventArgs e) => OpenGroupMenu.IsOpen = false;

    private void RefreshGroupList()
    {
        GroupList.ItemsSource = _s.Groups.Select(g => new GroupItem { Group = g, Open = _tabs.Count(t => GroupOf(t) == g) }).ToList();
        GroupListEmpty.Visibility = _s.Groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool canNew = _active != null || _selected.Count > 1;
        GroupNewItem.Visibility = GroupNewSep.Visibility = canNew ? Visibility.Visible : Visibility.Collapsed;
        if (_selected.Count > 1) GroupNewText.Text = $"New group with the {_selected.Count} selected files";
        else if (_active != null) GroupNewText.Text = $"New group with “{_active.Name}”";
    }

    private async void GroupOpen_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GroupItem item) return;
        OpenGroupMenu.IsOpen = false;
        await OpenGroup(item.Group);
    }

    private void GroupDelete_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not GroupItem item) return;
        var g = item.Group;
        OpenGroupMenu.IsOpen = false;
        if (Dialogs.Ask(this, $"Delete the group “{g.Name}”?", "Its files aren't touched, and any that are open stay open.", "Delete", "Cancel") != 0) return;
        _s.Groups.Remove(g);
        _s.Save();
        GlideTabRows();
    }

    private void GroupNew_Click(object sender, RoutedEventArgs e)
    {
        OpenGroupMenu.IsOpen = false;
        if (_selected.Count > 1) NewGroup(_tabs.Where(_selected.Contains).ToList());
        else if (_active != null) NewGroup(new[] { _active });
    }
}
