using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Rodspaette.App;

/// <summary>Two open files shown side by side (split view). They share a row in the tabs list.</summary>
public sealed class SplitPair
{
    public DocumentTab Left { get; set; }
    public DocumentTab Right { get; set; }
    public SplitPair(DocumentTab left, DocumentTab right) { Left = left; Right = right; }
    public bool Has(DocumentTab t) => t == Left || t == Right;
    public DocumentTab Other(DocumentTab t) => t == Left ? Right : Left;
}

// Split view: two files side by side in the reading area, with a swap button on the line between them. A pair is made
// by letting a file go over one half of the page (OpenBeside), or over the middle of another file's row in the tabs
// list (JoinInList, 5.0). The side
// clicked last is the active one (the tool bar, the side panel and the keys work on it; a thin accent line runs
// along its top). A pair stays together in the tabs list, as one row with two halves, while another file is shown,
// and comes back on screen as a pair when either half is clicked.
public partial class MainWindow
{
    private const double SplitGap = 7;
    private static readonly Duration SwapTime = new(TimeSpan.FromMilliseconds(380));

    private readonly List<SplitPair> _pairs = new();
    private SplitPair? _split;   // the pair on screen (null: one file, or none)

    private SplitPair? PairOf(DocumentTab t) => _pairs.FirstOrDefault(p => p.Has(t));

    /// <summary>On screen (and not behind the home page).</summary>
    private bool IsShown(DocumentTab t) => !_home && _active != null && (_split != null ? _split.Has(t) : _active == t);

    private IEnumerable<PdfViewer> ShownViewers() => DocArea.Children.OfType<PdfViewer>();

    /// <summary>The rows of the tabs list, in order: a file of its own (a DocumentTab), a pair (a SplitPair), and for each
    /// group with files open, its first and last rows (GroupHead, GroupEnd) around them, where its first file is.</summary>
    private List<object> TabUnits()
    {
        var plain = new List<object>();   // files and pairs, in tab order
        foreach (var t in _tabs)
        {
            if (PairOf(t) is { } p) { if (!plain.Contains(p)) plain.Add(p); }
            else plain.Add(t);
        }
        var units = new List<object>();
        var listed = new HashSet<DocGroup>();
        foreach (var u in plain)
        {
            if (UnitGroup(u) is not { } g) { units.Add(u); continue; }
            if (!listed.Add(g)) continue;   // (already listed with its group)
            units.Add(new GroupHead { Group = g, Open = _tabs.Count(t => GroupOf(t) == g) });
            units.AddRange(plain.Where(x => UnitGroup(x) == g));
            units.Add(new GroupEnd { Group = g });
        }
        return units;
    }

    /// <summary>Puts the tabs in the order of <paramref name="units"/> (a pair: its left file, then its right).</summary>
    private void SetTabOrder(IEnumerable<object> units)
    {
        var order = new List<DocumentTab>();
        void Add(object u)
        {
            switch (u)
            {
                case SplitPair p: order.Add(p.Left); order.Add(p.Right); break;
                case DocumentTab t: order.Add(t); break;
                case GroupHead { Hidden: { } folded }: foreach (var x in folded) Add(x); break;   // (a folded-up group's files)
                case LooseHead loose: foreach (var x in loose.Hidden) Add(x); break;             // (the folded files in no group)
            }
        }
        foreach (var u in units) Add(u);
        if (order.Count != _tabs.Count || order.Distinct().Count() != order.Count || order.Except(_tabs).Any()) return;   // (can't happen)
        _tabs.Clear();
        _tabs.AddRange(order);
    }

    /// <summary>Keeps each pair together in the tabs list, left file first, where the pair's first file was, and each
    /// group's open files together where its first one was.</summary>
    private void KeepPairsTogether() => SetTabOrder(TabUnits());

    private bool _pairsComingBack;   // RestorePairs at launch

    /// <summary>Puts <paramref name="tab"/> on screen, with the other file of its pair beside it if it has one. A file going
    /// from the whole reading area to one half of it, or back, keeps its place in its pane: its page scales with the pane's
    /// width around the middle of the view, so a page that was centred and in full view still is (since 3.03).</summary>
    private void ShowView(DocumentTab tab)
    {
        var pair = PairOf(tab);
        var want = pair != null ? new[] { pair.Left, pair.Right } : new[] { tab };
        foreach (var t in want) WakeNow(t);   // (never draw a file that isn't loaded)
        var resized = want.Select(t => t.Viewer).Where(v => v.InHalf != (pair != null)).ToList();
        foreach (var v in resized) v.KeepPlace(DocArea.ActualWidth, atTop: _pairsComingBack);
        foreach (var v in ShownViewers().ToList())
            if (!want.Any(t => t.Viewer == v)) { v.CancelEditor(); DocArea.Children.Remove(v); }
        foreach (var t in want)
            if (!DocArea.Children.Contains(t.Viewer)) DocArea.Children.Insert(0, t.Viewer);   // under the line, the mark and the swap button
        _split = pair;
        LayoutPanes();
        if (resized.Count == 0) return;
        DocArea.UpdateLayout();
        foreach (var v in resized) v.PlaceKept();   // (if its new width hasn't already done it)
    }

    private void LayoutPanes()
    {
        bool split = _split != null;
        SplitGapCol.Width = new GridLength(split ? SplitGap : 0);
        RightPaneCol.Width = split ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        SplitLine.Visibility = SwapButton.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        foreach (var v in ShownViewers())
        {
            Grid.SetColumn(v, split && v == _split!.Right.Viewer ? 2 : 0);
            Grid.SetColumnSpan(v, split ? 1 : 3);
            v.InHalf = split;
        }
        UpdatePaneMark();
        ToolbarFollowsSplit();
    }

    /// <summary>The thin accent line along the top of the active side, and the side panel's note of whose
    /// chapters, bookmarks and markup it shows (split view only).</summary>
    private void UpdatePaneMark()
    {
        bool on = _split != null && _active != null && _split.Has(_active);
        ActivePaneMark.Visibility = PanelFileName.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        bool right = _active == _split!.Right;
        Grid.SetColumn(ActivePaneMark, right ? 2 : 0);
        PanelFileName.Text = (right ? "Right side · " : "Left side · ") + _active!.Name;
    }

    /// <summary>Split view: a press on either side makes that side the active one, as the very first thing the
    /// window does with the press, so everything after it (the mouse menu, the right-click menu, the page's own
    /// handling, the side panel) works on the side under the mouse. Before 3.02 the side changed only once the press
    /// reached the page, after the mouse menu had already looked for the active side under the mouse.</summary>
    private void ActivatePaneUnderMouse(MouseButtonEventArgs e)
    {
        if (_split == null || _home || e.OriginalSource is not DependencyObject src) return;
        while (src is not Visual && src != null) src = LogicalTreeHelper.GetParent(src);   // (text runs)
        if (src == null || !ShownViewers().Any(v => v.IsAncestorOf(src))) return;            // a page, not the swap button or a bar over it
        var under = ShownViewers().FirstOrDefault(v => new Rect(v.RenderSize).Contains(e.GetPosition(v)));
        var tab = under == _split.Left.Viewer ? _split.Left : under == _split.Right.Viewer ? _split.Right : null;
        if (tab != null && tab != _active) Activate(tab);
    }

    private void SwapSides_Click(object sender, RoutedEventArgs e)
    {
        if (_split != null) SwapSides(_split);
        _active?.Viewer.FocusView();
    }

    /// <summary>The two files of a pair change sides; on screen they slide past each other.</summary>
    private void SwapSides(SplitPair pair)
    {
        (pair.Left, pair.Right) = (pair.Right, pair.Left);
        KeepPairsTogether();
        RefreshTabs();
        _taskbar.Reorder(_tabs);
        if (pair != _split) return;
        double shift = (DocArea.ActualWidth + SplitGap) / 2;   // from one side's place to the other's
        LayoutPanes();
        Slide(pair.Left.Viewer, shift);     // was on the right: starts there and slides over
        Slide(pair.Right.Viewer, -shift);
        if (_active != null) Slide(ActivePaneMark, _active == pair.Left ? shift : -shift);
        SwapTurn.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(SwapTurn.Angle + 180, SwapTime) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
    }

    private static void Slide(FrameworkElement pane, double from)
    {
        var move = pane.RenderTransform as TranslateTransform ?? new TranslateTransform();
        pane.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(from, 0, SwapTime) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
    }

    /// <summary>Opens <paramref name="tab"/> (a file not on screen) on one side of what is on screen. With one file
    /// on screen the two become a pair, in that file's row. With a pair on screen, the file on that side gives up its
    /// place in the pair and gets a row of its own where the new file's row was. A pair the new file was in comes
    /// apart: its other file keeps the row (and a replaced file goes right after it).</summary>
    private void OpenBeside(DocumentTab tab, bool left)
    {
        if (_active == null || IsShown(tab)) return;
        var units = TabUnits();
        var old = PairOf(tab);
        int from = units.IndexOf(old != null ? old : tab);
        if (old != null) { _pairs.Remove(old); units[from] = old.Other(tab); }
        if (_split is { } pair)
        {
            var replaced = left ? pair.Left : pair.Right;
            SetGroup(tab, GroupOf(pair.Other(replaced)));   // (a pair's files are in the same group: the one staying's)
            if (left) pair.Left = tab; else pair.Right = tab;
            if (old != null) units.Insert(from + 1, replaced);
            else units[from] = replaced;
        }
        else
        {
            var shown = _active;
            SetGroup(tab, GroupOf(shown));   // (it joins the file on screen in its row, and in its group or none)
            var p = new SplitPair(left ? tab : shown, left ? shown : tab);
            if (old == null) units.RemoveAt(from);
            units[units.IndexOf(shown)] = p;
            _pairs.Add(p);
        }
        SetTabOrder(units);
        SyncGroupOrder();
        Activate(tab);
        _taskbar.Reorder(_tabs);
    }

    /// <summary>At launch (with "Open where I left off"): the pairs open last time, together again.</summary>
    private void RestorePairs()
    {
        foreach (var names in _s.SessionPairs)
        {
            if (names is not { Length: 2 }) continue;
            var l = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, names[0], StringComparison.OrdinalIgnoreCase));
            var r = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, names[1], StringComparison.OrdinalIgnoreCase));
            if (l == null || r == null || l == r || PairOf(l) != null || PairOf(r) != null) continue;
            _pairs.Add(new SplitPair(l, r));
        }
        if (_pairs.Count == 0) return;
        KeepPairsTogether();
        _pairsComingBack = true;   // (the halves open at their page, as the files do)
        try { if (_active != null) Activate(_active); }   // its pair (if it has one) comes on screen
        finally { _pairsComingBack = false; }
        RefreshTabs();
        _taskbar.Reorder(_tabs);
        RestoreToolbarHalf();
    }
}
