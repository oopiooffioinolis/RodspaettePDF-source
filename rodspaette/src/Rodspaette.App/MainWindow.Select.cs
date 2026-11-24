using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Rodspaette.App;

// Picking several files in the tabs list at once (since 3.09): draw a box over them from empty space in the list,
// Shift+click for a run of them, Ctrl+click for one more (or one less), Shift+↑/↓ to stretch the run (after a click in the
// list). Picked files are tinted; drag one of them and the others go with it (into a group's box, or out of one),
// and right-click one of them for what can be done to them all (a new group, another group, out of their groups,
// close). A plain click on a file, a click on empty space or Esc ends the picking. The list scrolls (its rows and the
// recent files together) when there are more files than fit, also by itself while a file is dragged, or a box drawn,
// near its top or bottom.
public partial class MainWindow
{
    private readonly HashSet<DocumentTab> _selected = new();   // the picked files (none: only the shown one is "picked")
    private DocumentTab? _selAnchor, _selEnd;                   // where a Shift run starts, and its moving end
    private bool _listKeys;                                     // the last press was in the files pane: Shift+↑/↓ and Esc act there
    private DocumentTab? _activeShown;                          // the shown file whose row was last brought into sight

    private Point? _boxPress;                                   // pressed on empty space in the list (FilesContent coordinates)
    private bool _boxing;                                       // a box is being drawn to pick files with
    private HashSet<DocumentTab> _boxBase = new();              // picked before the box (with Ctrl, the box adds to them)

    private const double EdgeReach = 60;   // how far above or below the list a held row or box still scrolls it
    private const double EdgeZone = 28;    // the band along the top and bottom of the list that scrolls it
    private const double EdgeSpeed = 18;   // the fastest it scrolls, per frame (at the very edge, and beyond)

    private void InitSelection()
    {
        FilesContent.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _boxPress = null;
            if (_drag != null || OnControl(e.OriginalSource as DependencyObject)) return;   // a row or a button: its own
            _boxPress = e.GetPosition(FilesContent);
        };
        FilesContent.PreviewMouseMove += (_, e) =>
        {
            if (_boxing) { UpdateBox(); e.Handled = true; return; }
            if (_boxPress is not { } at) return;
            if (e.LeftButton != MouseButtonState.Pressed) { _boxPress = null; return; }
            if ((e.GetPosition(FilesContent) - at).Length < 5) return;
            if (!FilesContent.CaptureMouse()) { _boxPress = null; return; }
            _boxing = true;
            _boxBase = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? new HashSet<DocumentTab>(_selected) : new HashSet<DocumentTab>();
            PickBox.Visibility = Visibility.Visible;
            EdgeScroll(true);
            UpdateBox();
            e.Handled = true;
        };
        FilesContent.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_boxing) { e.Handled = true; FilesContent.ReleaseMouseCapture(); return; }   // (→ LostMouseCapture)
            if (_boxPress != null && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ClearSelection();   // a click on empty space
            _boxPress = null;
        };
        FilesContent.LostMouseCapture += (_, e) =>
        {
            // (LostMouseCapture bubbles: a row's button giving up the mouse lands here too)
            if (_boxing && ReferenceEquals(e.OriginalSource, FilesContent)) EndBox();
        };
    }

    /// <summary>A press on a row or a button (not on empty space). A group's first row counts as a row all along (anywhere
    /// on it, a drag moves the group: 3.14).</summary>
    private bool OnControl(DependencyObject? d)
    {
        for (; d != null && d != FilesContent; d = d is Visual or Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ButtonBase or FrameworkElement { DataContext: GroupHead }) return true;
        return false;
    }

    // ---------------------------------------------------------------- picking

    /// <summary>The picked files shown as picked (tinted), on the rows there are.</summary>
    private void ShowSelection()
    {
        foreach (var item in TabsList.Items)
            switch (item)
            {
                case TabRow r: r.Selected = _selected.Contains(r.Tab); break;
                case PairRow p: p.Left.Selected = _selected.Contains(p.Left.Tab); p.Right.Selected = _selected.Contains(p.Right.Tab); break;
            }
    }

    private void ClearSelection()
    {
        if (_selected.Count == 0) return;
        _selected.Clear();
        ShowSelection();
    }

    /// <summary>The files from <paramref name="a"/> to <paramref name="b"/> as the list shows them, both included.</summary>
    private void SelectRange(DocumentTab a, DocumentTab b)
    {
        var files = ListedFiles();
        int i = files.IndexOf(a), j = files.IndexOf(b);
        if (i < 0 || j < 0) return;
        if (i > j) (i, j) = (j, i);
        _selected.Clear();
        for (int k = i; k <= j; k++) _selected.Add(files[k]);
        ShowSelection();
    }

    /// <summary>A click on a file: on its own, it's shown (and the picking ends); with Shift, the files from where the
    /// picking started (the last plain or Ctrl+click) to it are picked; with Ctrl, it's picked too (or no longer).</summary>
    private void TabRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TabRow row) return;
        _listKeys = true;
        var keys = Keyboard.Modifiers;
        if (keys.HasFlag(ModifierKeys.Shift)) { SelectTo(row.Tab); return; }
        if (keys.HasFlag(ModifierKeys.Control)) { ToggleSelected(row.Tab); return; }
        ClearSelection();
        _selAnchor = _selEnd = row.Tab;
        Activate(row.Tab);
    }

    private void SelectTo(DocumentTab tab)
    {
        var files = ListedFiles();
        var anchor = _selAnchor is { } a && files.Contains(a) ? a : _active is { } act && files.Contains(act) ? act : tab;
        _selAnchor = anchor;
        _selEnd = tab;
        SelectRange(anchor, tab);
    }

    private void ToggleSelected(DocumentTab tab)
    {
        // (the first Ctrl+click picks the file clicked last, or the one shown, as well)
        if (_selected.Count == 0)
        {
            var files = ListedFiles();
            var first = _selAnchor is { } a && files.Contains(a) ? a : _active is { } act && files.Contains(act) ? act : null;
            if (first != null && first != tab) _selected.Add(first);
        }
        if (!_selected.Remove(tab)) _selected.Add(tab);
        _selAnchor = _selEnd = tab;
        ShowSelection();
    }

    /// <summary>Shift+↑/↓: the run of picked files grows (or shrinks) by a file at its moving end.</summary>
    private void ExtendSelection(int step)
    {
        var files = ListedFiles();
        if (files.Count == 0) return;
        var anchor = _selAnchor is { } a && files.Contains(a) ? a : _active is { } act && files.Contains(act) ? act : files[0];
        var end = _selEnd is { } b && files.Contains(b) ? b : anchor;
        _selAnchor = anchor;
        _selEnd = files[Math.Clamp(files.IndexOf(end) + step, 0, files.Count - 1)];
        SelectRange(anchor, _selEnd);
        RowIntoView(_selEnd);
    }

    /// <summary>Scrolls the list just enough to show <paramref name="tab"/>'s row.</summary>
    private void RowIntoView(DocumentTab? tab)
    {
        if (tab == null || !FilesScroll.IsVisible) return;
        for (int i = 0; i < TabsList.Items.Count; i++)
        {
            if (!(TabsList.Items[i] is TabRow r && r.Tab == tab || TabsList.Items[i] is PairRow p && p.Pair.Has(tab))) continue;
            if (TabsList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement row) row.BringIntoView();
            return;
        }
    }

    /// <summary>The files the list shows (not folded away), in its order.</summary>
    private List<DocumentTab> ListedFiles()
    {
        var files = new List<DocumentTab>();
        foreach (var item in TabsList.Items)
            if (item is TabRow r) files.Add(r.Tab);
            else if (item is PairRow p) { files.Add(p.Pair.Left); files.Add(p.Pair.Right); }
        return files;
    }

    /// <summary>After the list is rebuilt: a file shown in the meantime (from the taskbar, a key, Open…) has its row
    /// brought into sight, files closed or folded away are no longer picked, and the files to load are settled.</summary>
    private void AfterTabRows()
    {
        var listed = ListedFiles();
        _selected.RemoveWhere(t => !listed.Contains(t));
        QueueSettle();
        if (_active == _activeShown) return;
        _activeShown = _active;
        var shown = _active;
        Dispatcher.InvokeAsync(() => RowIntoView(shown), DispatcherPriority.Loaded);
    }

    // ---------------------------------------------------------------- the box

    /// <summary>The box from where it was started to the mouse; every file whose row (or half of a pair's row) it
    /// touches is picked.</summary>
    private void UpdateBox()
    {
        if (_boxPress is not { } a) return;
        var m = Mouse.GetPosition(FilesContent);
        var b = new Point(Math.Clamp(m.X, 0, FilesContent.ActualWidth), Math.Clamp(m.Y, 0, FilesContent.ActualHeight));
        var box = new Rect(a, b);
        Canvas.SetLeft(PickBox, box.X);
        Canvas.SetTop(PickBox, box.Y);
        PickBox.Width = box.Width;
        PickBox.Height = box.Height;
        bool Touches(FrameworkElement el) => box.IntersectsWith(new Rect(el.TranslatePoint(new Point(0, 0), FilesContent), el.RenderSize));
        var picked = new HashSet<DocumentTab>(_boxBase);
        for (int i = 0; i < TabsList.Items.Count; i++)
        {
            if (TabsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement row) continue;
            switch (TabsList.Items[i])
            {
                case TabRow r when Touches(row):
                    picked.Add(r.Tab);
                    break;
                case PairRow p:
                    foreach (var t in new[] { p.Pair.Left, p.Pair.Right })
                        if (FindHalf(row, t) is { } half && Touches(half)) picked.Add(t);
                    break;
            }
        }
        _selected.Clear();
        _selected.UnionWith(picked);
        ShowSelection();
    }

    private void EndBox()
    {
        _boxing = false;
        _boxPress = null;
        EdgeScroll(false);
        PickBox.Visibility = Visibility.Collapsed;
        var files = _tabs.Where(_selected.Contains).ToList();
        _selAnchor = files.FirstOrDefault();
        _selEnd = files.LastOrDefault();
        _listKeys = true;
    }

    // ---------------------------------------------------------------- scrolling by itself

    private bool _edgeScrolling;

    private void EdgeScroll(bool on)
    {
        if (on == _edgeScrolling) return;
        _edgeScrolling = on;
        if (on) CompositionTarget.Rendering += EdgeScrollFrame;
        else CompositionTarget.Rendering -= EdgeScrollFrame;
    }

    /// <summary>While a file is held (or a box drawn) near the top or bottom of the list, or a little beyond, the list
    /// scrolls that way, faster the nearer the edge; what's under the mouse follows.</summary>
    private void EdgeScrollFrame(object? sender, EventArgs e)
    {
        if (!FilesScroll.IsVisible || FilesScroll.ScrollableHeight <= 0) return;
        var p = Mouse.GetPosition(FilesScroll);
        double h = FilesScroll.ActualHeight;
        if (p.X < -ListSlop || p.X > FilesScroll.ActualWidth + ListSlop || p.Y < -EdgeReach || p.Y > h + EdgeReach) return;
        double step = 0;
        if (p.Y < EdgeZone) step = -EdgeSpeed * Math.Pow(Math.Min(1, (EdgeZone - p.Y) / EdgeZone), 2);
        else if (p.Y > h - EdgeZone) step = EdgeSpeed * Math.Pow(Math.Min(1, (p.Y - (h - EdgeZone)) / EdgeZone), 2);
        if (Math.Abs(step) < 0.05) return;
        double before = FilesScroll.VerticalOffset;
        FilesScroll.ScrollToVerticalOffset(before + step);
        FilesScroll.UpdateLayout();
        if (Math.Abs(FilesScroll.VerticalOffset - before) < 0.01) return;
        if (_drag is { Landing: false } d) FollowMouse(d);
        else if (_boxing) UpdateBox();
    }

    // ---------------------------------------------------------------- what can be done to the picked files

    /// <summary>Right-click on one of several picked files: what can be done to them all.</summary>
    private void SelectionMenu()
    {
        var files = _tabs.Where(_selected.Contains).ToList();
        int n = files.Count;
        var m = new PopupMenu();
        m.Item($"New group with these {n} files…", null, () => NewGroup(files), Icons.Folder);
        foreach (var g in _s.Groups.Take(8))
            m.Item($"Move them to “{g.Name}”", null, () => MoveFilesToGroup(files, g), dot: GroupBrush(g.Color, 0xFF));
        if (files.Any(t => GroupOf(t) != null)) m.Item("Take them out of their groups", null, () => MoveFilesToGroup(files, null));
        m.Separator();
        m.Item($"Close {n} tabs", null, async () => await CloseFiles(files), Icons.Close);
        m.Open(TabsList);
    }

    private void MoveFilesToGroup(IReadOnlyCollection<DocumentTab> files, DocGroup? g)
    {
        foreach (var t in files) SetRowGroup(t, g);
        GlideTabRows();   // (they go to the group's others, where its first file is)
        SyncGroupOrder();
    }

    /// <summary>Closes the files one by one (stopping if one with unsaved changes is kept open).</summary>
    private async Task CloseFiles(IReadOnlyCollection<DocumentTab> files)
    {
        foreach (var t in files.ToList())
            if (_tabs.Contains(t) && !await CloseTab(t)) return;
        ClearSelection();
    }

    /// <summary>Several picked files let go together in the list: they go to the gap, in the order they were in, into the
    /// group whose box the gap is in (or out of any). A pair goes as a pair when both its files are picked; a file picked
    /// without its pair's other file leaves the pair, as when a half of a pair's row is dragged away.</summary>
    private void MoveSelection(TabDrag d)
    {
        var picked = new HashSet<DocumentTab>(d.Others) { d.Tab };
        int gap = d.Pair == null ? (d.To < d.From ? d.To : d.To + 1) : d.To;   // the gap is just before this row of d.Units
        var group = GroupAt(d.Units, gap);
        var moving = new List<object>();
        var units = new List<object>();
        int at = 0;
        DocumentTab? shownStays = null;
        for (int i = 0; i <= d.Units.Count; i++)
        {
            if (i == gap) at = units.Count;
            if (i == d.Units.Count) break;
            switch (d.Units[i])
            {
                case DocumentTab t when picked.Contains(t):
                    moving.Add(t);
                    break;
                case SplitPair p when picked.Contains(p.Left) && picked.Contains(p.Right):
                    moving.Add(p);
                    break;
                case SplitPair p when picked.Contains(p.Left) || picked.Contains(p.Right):
                    var goes = picked.Contains(p.Left) ? p.Left : p.Right;
                    var stays = p.Other(goes);
                    _pairs.Remove(p);
                    if (_split == p) shownStays = stays;
                    units.Add(stays);
                    moving.Add(goes);
                    break;
                case var u:
                    units.Add(u);
                    break;
            }
        }
        units.InsertRange(at, moving);
        foreach (var u in moving)
            if (u is SplitPair p) { SetGroup(p.Left, group); SetGroup(p.Right, group); }
            else if (u is DocumentTab t) SetGroup(t, group);
        SetTabOrder(units);
        SyncGroupOrder();
        if (shownStays == null) return;
        ShowView(shownStays);   // (a pair on screen that came apart: its other file stays on screen, on its own)
        if (_active != shownStays) Activate(shownStays);
    }
}
