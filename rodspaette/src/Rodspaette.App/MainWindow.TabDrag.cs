using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Rodspaette.App;

// Drag a tab out of the tabs list, the way apps move about on a phone's home screen: the pressed row lifts off and
// follows the mouse anywhere in the window, and the rows it passes glide out of its way. Let go over the list and it
// glides into the gap; over the left or right half of the page (a file that isn't on screen) and it opens there,
// beside what is on screen (split view); anywhere else and it flies back to its place. One half of a pair's row can
// be let go over the other half (the two swap sides) or elsewhere in the list (the pair comes apart). A group's box is
// a first and a last row around its files: let go between them, a file joins that group; outside them, it's in none.
// The tabs change as soon as it's let go; the list's rows are rebuilt once everything has come to rest. A row that is
// one of several picked files carries the others with it (since 3.09): they go to where it's let go, in their order,
// and the list scrolls while the row is held near its top or bottom. A group's first row lifts the whole group
// (since 3.12): its rows and box leave the list, which closes up behind it (4.01), and let go between other rows
// (outside other groups' boxes) the group goes there, its files with it. Held over the middle of another file's own row
// (not near its top or bottom edge), the half of that row it would take is marked, and let go there the two become a
// pair, shown side by side (since 5.0): the way a pair is made by letting a file go over the page, and the other way
// round from pulling one half of a pair's row out of it. A half of a pair can be let go over another file's row too.
public partial class MainWindow
{
    private static readonly Duration LiftTime = new(TimeSpan.FromMilliseconds(140));
    private static readonly Duration GlideTime = new(TimeSpan.FromMilliseconds(240));
    private static readonly Duration LandTime = new(TimeSpan.FromMilliseconds(260));
    private const double LiftScale = 1.03;
    private const double ListSlop = 30;   // how far beside the list a row still counts as over it

    private enum DropAt { Nowhere, List, Swap, Page, Join }

    private DocumentTab? _pressedTab;   // pressed, not dragged (yet)
    private DocGroup? _pressedGroup;    // a group's first row, pressed
    private Point _pressedAt;
    private TabDrag? _drag;             // the drag under way, until it has come to rest

    private sealed class TabDrag
    {
        public required DocumentTab Tab { get; init; }
        public required SplitPair? Pair { get; init; }          // lifted from this pair's row (one half of it)
        public required List<DocumentTab> Order { get; init; }  // the tabs when it was lifted (to notice one coming or going)
        public required List<object> Units { get; init; }      // the list's rows then: a DocumentTab, a SplitPair, a GroupHead or GroupEnd
        public required List<DocumentTab> Others { get; init; } // the other picked files it carries (in list order)
        public DocGroup? Group { get; init; }                  // lifted by its first row: a whole group (Tab is one of its files)
        public int GroupEnd { get; init; }                     // ... the row its box ends with
        public double RunH { get; init; }                      // ... and the height of all its rows, first to last
        public int RunLength => GroupEnd - From + 1;
        public required int From { get; init; }                // the row it was lifted from
        public required FrameworkElement[] Rows { get; init; }
        public required double[] Tops { get; init; }
        public required double[] Heights { get; init; }
        public required TranslateTransform[] Shifts { get; init; }
        public required double[] Targets { get; init; }        // where each row is gliding to (an offset from its place)
        public double RoomTarget;                              // room added under the list (a row coming in, or going)
        public required FrameworkElement Source { get; init; } // the row, or the half of a pair's row, it was lifted from
        public TranslateTransform? OtherShift { get; init; }   // the other half of its pair's row (glides over for a swap)
        public Rect OtherHome { get; init; }
        public double OtherTarget;
        public required FrameworkElement Ghost { get; init; }  // the lifted row, floating over the window
        public required TranslateTransform Move { get; init; }
        public required ScaleTransform Lift { get; init; }
        public required DropShadowEffect Shadow { get; init; }
        public required Vector Grip { get; init; }             // where the mouse holds it, from its corner
        public required Rect Home { get; init; }               // where it was lifted from (DragLayer coordinates)
        public DropAt At;
        public int To;                                         // the gap in the list (At == List)
        public bool LeftSide;                                  // the half of the page (At == Page), or of the row (Join)
        public int JoinRow = -1;                               // the row of the file it would make a pair with (At == Join)
        public bool LetGo;                                     // the mouse button came up (not: the window lost the mouse)
        public bool Landing;
        public double H => Heights[From];
    }

    private void InitTabDrag()
    {
        TabsList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _pressedTab = _drag == null ? RowAt(e.OriginalSource as DependencyObject)?.Tab : null;   // (while one lands, a press is a plain click)
            _pressedGroup = _drag == null && _pressedTab == null ? HeadAt(e.OriginalSource as DependencyObject)?.Group : null;
            _pressedAt = e.GetPosition(TabsList);
        };
        TabsList.PreviewMouseMove += (_, e) =>
        {
            if (_drag is { Landing: false } d)
            {
                // the button came up somewhere we didn't hear about: let go there
                if (e.LeftButton != MouseButtonState.Pressed) { d.LetGo = true; TabsList.ReleaseMouseCapture(); }
                else FollowMouse(d);
                e.Handled = true;
                return;
            }
            if (_pressedTab == null && _pressedGroup == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { _pressedTab = null; _pressedGroup = null; return; }
            if ((e.GetPosition(TabsList) - _pressedAt).Length < 6) return;
            var (tab, group) = (_pressedTab, _pressedGroup);
            _pressedTab = null;
            _pressedGroup = null;
            // Takes the press from the row's button, so letting go doesn't open or close a tab. The button's
            // LostMouseCapture bubbles up to TabsList as this happens, so the drag must only exist once the capture
            // is ours (in 2.05 that bubbled event ended the drag at once and left TabsList holding the mouse for good).
            if (!TabsList.CaptureMouse()) return;
            if (!(group != null ? LiftGroup(group) : LiftTab(tab!))) { TabsList.ReleaseMouseCapture(); return; }
            FollowMouse(_drag!);
            e.Handled = true;
        };
        TabsList.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_drag is { Landing: false } d) { e.Handled = true; d.LetGo = true; TabsList.ReleaseMouseCapture(); }
            else { _pressedTab = null; _pressedGroup = null; }
        };
        TabsList.LostMouseCapture += (_, e) =>
        {
            // LostMouseCapture bubbles: a row button giving up its capture lands here too, but only TabsList's own loss counts
            if (_drag is not { Landing: false } d || !ReferenceEquals(e.OriginalSource, TabsList)) return;
            if (!d.LetGo) d.At = DropAt.Nowhere;   // the window lost the mouse (another window came up): it goes back
            LandTab(d);
        };
    }

    private static TabRow? RowAt(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is FrameworkElement { DataContext: TabRow row }) return row;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    /// <summary>The half of a pair's row that shows <paramref name="tab"/>.</summary>
    private static FrameworkElement? FindHalf(DependencyObject row, DocumentTab tab)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(row); i++)
        {
            var c = VisualTreeHelper.GetChild(row, i);
            if (c is ContentPresenter { Content: TabRow r } half && r.Tab == tab) return half;
            if (FindHalf(c, tab) is { } found) return found;
        }
        return null;
    }

    /// <summary>Lifts <paramref name="tab"/>'s row (or its half of a pair's row) off the list: a copy of it floats over
    /// the window, a little bigger, solid and with a shadow, and the row stays behind, empty, as its place.</summary>
    private bool LiftTab(DocumentTab tab)
    {
        BuildTabRows();   // rows matching the tabs as they are now
        TabsList.UpdateLayout();
        var units = ShownUnits();
        var pair = PairOf(tab);
        int from = units.IndexOf(pair != null ? pair : tab);
        int n = units.Count;
        if (from < 0 || MeasureRows(n) is not { } measured) return false;
        var (rows, tops, heights, shifts) = measured;
        var source = pair == null ? rows[from] : FindHalf(rows[from], tab);
        var other = pair == null ? null : FindHalf(rows[from], pair.Other(tab));
        if (source == null || (pair != null && other == null)) return false;
        // one of several picked files: the others go with it (their rows fade while it's away); a file that isn't
        // picked goes on its own, and the picking ends
        var others = _selected.Count > 1 && _selected.Contains(tab) ? _tabs.Where(t => t != tab && _selected.Contains(t)).ToList() : new List<DocumentTab>();
        if (others.Count == 0 && _selected.Count > 0) ClearSelection();
        foreach (var t in others)
            if (RowOf(t, units, rows) is { } r) r.Opacity = 0.35;
        TranslateTransform? otherShift = null;
        if (other != null) other.RenderTransform = otherShift = new TranslateTransform();

        var home = new Rect(source.TranslatePoint(new Point(0, 0), DragLayer), source.RenderSize);
        var lift = new ScaleTransform(1, 1);
        var move = new TranslateTransform(home.X, home.Y);
        var shadow = new DropShadowEffect { Color = Colors.Black, Direction = 270, ShadowDepth = 4, BlurRadius = 16, Opacity = 0 };
        var ghost = new ContentPresenter
        {
            Content = new TabRow { Tab = tab, Dragged = true, Count = others.Count > 0 ? $"{others.Count + 1}" : null },
            ContentTemplate = (DataTemplate)TabsList.FindResource(new DataTemplateKey(typeof(TabRow))),
            Width = home.Width,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { lift, move } },
            Effect = shadow,
        };
        DragLayer.Children.Add(ghost);
        source.Opacity = 0;   // its place, empty while it's away
        _drag = new TabDrag
        {
            Tab = tab, Pair = pair, Order = _tabs.ToList(), Units = units, Others = others, From = from,
            Rows = rows, Tops = tops, Heights = heights, Shifts = shifts, Targets = new double[n],
            Source = source, OtherShift = otherShift,
            OtherHome = other == null ? Rect.Empty : new Rect(other.TranslatePoint(new Point(0, 0), DragLayer), other.RenderSize),
            Ghost = ghost, Move = move, Lift = lift, Shadow = shadow,
            Grip = TabsList.TranslatePoint(_pressedAt, DragLayer) - home.TopLeft, Home = home, To = from,
        };
        Ease(lift, ScaleTransform.ScaleXProperty, LiftScale, LiftTime);
        Ease(lift, ScaleTransform.ScaleYProperty, LiftScale, LiftTime);
        Ease(shadow, DropShadowEffect.OpacityProperty, 0.3, LiftTime);
        FollowRowsWithBoxes(true);   // group boxes stretch and shrink with the rows gliding about in them
        EdgeScroll(true);
        return true;
    }

    /// <summary>Where every row of the list is, each with a fresh shift for gliding out of the way.</summary>
    private (FrameworkElement[] rows, double[] tops, double[] heights, TranslateTransform[] shifts)? MeasureRows(int n)
    {
        var rows = new FrameworkElement[n];
        var tops = new double[n];
        var heights = new double[n];
        var shifts = new TranslateTransform[n];
        for (int i = 0; i < n; i++)
        {
            if (TabsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement row) return null;
            rows[i] = row;
            tops[i] = row.TranslatePoint(new Point(0, 0), TabsList).Y;
            heights[i] = row.ActualHeight;
        }
        for (int i = 0; i < n; i++) rows[i].RenderTransform = shifts[i] = new TranslateTransform();
        return (rows, tops, heights, shifts);
    }

    /// <summary>Lifts a whole group by its first row: a copy of its first row, in its box's colour, floats over the
    /// window, and its files' rows fade where they are until it lands.</summary>
    private bool LiftGroup(DocGroup group)
    {
        BuildTabRows();
        TabsList.UpdateLayout();
        var units = ShownUnits();
        int from = units.FindIndex(u => u is GroupHead h && h.Group == group);
        if (from < 0) return false;
        int end = units.FindIndex(from + 1, u => u is GroupEnd);
        var files = _tabs.Where(t => GroupOf(t) == group).ToList();
        int n = units.Count;
        if (end < 0 || files.Count == 0 || MeasureRows(n) is not { } measured) return false;
        var (rows, tops, heights, shifts) = measured;
        var source = rows[from];
        // the whole group leaves the list (its rows and its box), which closes up behind it
        for (int i = from; i <= end; i++) rows[i].Opacity = 0;
        if (_boxes.TryGetValue(group, out var box)) { box.BeginAnimation(UIElement.OpacityProperty, null); box.Opacity = 0; }

        var home = new Rect(source.TranslatePoint(new Point(0, 0), DragLayer), source.RenderSize);
        var lift = new ScaleTransform(1, 1);
        var move = new TranslateTransform(home.X, home.Y);
        var shadow = new DropShadowEffect { Color = Colors.Black, Direction = 270, ShadowDepth = 4, BlurRadius = 16, Opacity = 0 };
        var under = (Theme.GetBrush("Card") as SolidColorBrush)?.Color ?? Colors.White;
        var tint = ((SolidColorBrush)GroupBrush(group.Color, 0xFF)).Color;
        Color Mix(double a) => Color.FromRgb((byte)(under.R + (tint.R - under.R) * a), (byte)(under.G + (tint.G - under.G) * a), (byte)(under.B + (tint.B - under.B) * a));
        var ghost = new Border
        {
            Child = new ContentPresenter
            {
                Content = (GroupHead)units[from],
                ContentTemplate = (DataTemplate)TabsList.FindResource(new DataTemplateKey(typeof(GroupHead))),
            },
            Background = new SolidColorBrush(Mix(0.22)),   // (solid: what it passes over doesn't show through)
            BorderBrush = GroupBrush(group.Color, 0x80),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Width = home.Width,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { lift, move } },
            Effect = shadow,
        };
        DragLayer.Children.Add(ghost);
        _drag = new TabDrag
        {
            Tab = files[0], Pair = null, Order = _tabs.ToList(), Units = units, Others = new List<DocumentTab>(), From = from,
            Group = group, GroupEnd = end, RunH = tops[end] + heights[end] - tops[from],
            Rows = rows, Tops = tops, Heights = heights, Shifts = shifts, Targets = new double[n],
            Source = source, OtherShift = null, OtherHome = Rect.Empty,
            Ghost = ghost, Move = move, Lift = lift, Shadow = shadow,
            Grip = TabsList.TranslatePoint(_pressedAt, DragLayer) - home.TopLeft, Home = home, To = from,
        };
        Ease(lift, ScaleTransform.ScaleXProperty, LiftScale, LiftTime);
        Ease(lift, ScaleTransform.ScaleYProperty, LiftScale, LiftTime);
        Ease(shadow, DropShadowEffect.OpacityProperty, 0.3, LiftTime);
        FollowRowsWithBoxes(true);
        EdgeScroll(true);
        // (the list closes up behind it at once: the gap left is only as tall as the row being held)
        for (int i = 0; i < n; i++) Glide(_drag, i, GapShift(_drag, i), GlideTime);
        MakeRoom(_drag, _drag.H - _drag.RunH, GlideTime);
        return true;
    }

    // A lifted group's places are counted among the other rows, the list as it is without the group (closed up):
    // place k is just before the k-th of them (k = their count: after the last).

    /// <summary>Where the lifted group is held, as a place among the other rows: never inside another group's box (it goes
    /// to the nearer end of that box).</summary>
    private static int GroupPlace(TabDrag d, double middle)
    {
        int to = 0;
        for (int i = 0; i < d.Rows.Length; i++)
        {
            if (i >= d.From && i <= d.GroupEnd) continue;
            if (d.Tops[i] + d.Heights[i] / 2 - (i > d.GroupEnd ? d.RunH : 0) < middle) to++;
        }
        int gap = to < d.From ? to : to + d.RunLength;   // the same place, just before this row of d.Units
        if (GroupAt(d.Units, gap) is { } inside && inside != d.Group)
        {
            int head = d.Units.FindLastIndex(gap - 1, u => u is GroupHead h && h.Group == inside);
            int end = d.Units.FindIndex(gap, u => u is GroupEnd e && e.Group == inside);
            if (head >= 0 && end >= 0) gap = gap - head <= end + 1 - gap ? head : end + 1;
        }
        return gap <= d.From ? gap : gap - d.RunLength;
    }

    /// <summary>The top of the gap the lifted group would land in (the list closed up without it).</summary>
    private static double GroupSlotTop(TabDrag d)
    {
        int n = d.Rows.Length;
        int below = d.To < d.From ? d.To : d.To + d.RunLength;   // the row just under the gap, in d.Units
        if (below < n) return d.Tops[below] - (below > d.GroupEnd ? d.RunH : 0);
        int last = n - 1 > d.GroupEnd ? n - 1 : d.From - 1;      // at the very end: under the last other row
        return last < 0 ? d.Tops[d.From] : d.Tops[last] + d.Heights[last] - (last > d.GroupEnd ? d.RunH : 0);
    }

    /// <summary>A lifted group let go: its rows (first, files, last) go to the gap, together.</summary>
    private void MoveGroup(TabDrag d)
    {
        var run = d.Units.GetRange(d.From, d.RunLength);
        var units = d.Units.ToList();
        units.RemoveRange(d.From, run.Count);
        units.InsertRange(d.To, run);
        SetTabOrder(units);
        SyncGroupOrder();
    }

    /// <summary>The row, or the half of a pair's row, that shows <paramref name="tab"/>.</summary>
    private static FrameworkElement? RowOf(DocumentTab tab, List<object> units, FrameworkElement[] rows)
    {
        for (int i = 0; i < units.Count; i++)
        {
            if (units[i] == tab) return rows[i];
            if (units[i] is SplitPair p && p.Has(tab)) return FindHalf(rows[i], tab);
        }
        return null;
    }

    /// <summary>The lifted row follows the mouse; the rows make room where it would land, and the page shows the half
    /// it would open on.</summary>
    private void FollowMouse(TabDrag d)
    {
        var m = Mouse.GetPosition(DragLayer);
        d.Move.X = m.X - d.Grip.X;
        d.Move.Y = m.Y - d.Grip.Y;
        (d.At, d.To, d.LeftSide) = DropTarget(d);
        // (over the middle of another file's row, the rows stay where they are, so that row stays under the mouse)
        for (int i = 0; i < d.Rows.Length; i++) Glide(d, i, d.At switch { DropAt.List => GapShift(d, i), DropAt.Join => d.Targets[i], _ => 0 }, GlideTime);
        MakeRoom(d, d.At switch { DropAt.List => d.Group != null ? d.H - d.RunH : d.Pair != null ? d.H : 0, DropAt.Join => d.RoomTarget, _ => 0 }, GlideTime);
        GlideOther(d, d.At == DropAt.Swap ? d.Home.X - d.OtherHome.X : 0, GlideTime);
        ShowSplitPreview(d.At == DropAt.Page ? d : null);
        ShowJoinMark(d);
    }

    /// <summary>How far row <paramref name="i"/> moves to open the gap at d.To.</summary>
    private static double GapShift(TabDrag d, int i)
    {
        if (d.Group != null)
        {
            // a group: its own rows stay where they were, out of sight; the rows under them close up, and the rows from
            // the gap down move down by the held row's height
            if (i >= d.From && i <= d.GroupEnd) return 0;
            int place = i < d.From ? i : i - d.RunLength;
            return (i > d.GroupEnd ? -d.RunH : 0) + (place >= d.To ? d.H : 0);
        }
        if (d.Pair != null) return i >= d.To ? d.H : 0;   // a row coming in: the rows from the gap down move down
        if (i > d.From && i <= d.To) return -d.H;           // its own row moved down: the rows it passed move up
        if (i < d.From && i >= d.To) return d.H;            // ... or up: they move down
        return 0;
    }

    /// <summary>Where the lifted row would go if let go now.</summary>
    private (DropAt, int, bool) DropTarget(TabDrag d)
    {
        int n = d.Rows.Length;
        var p = Mouse.GetPosition(TabsList);
        double middle = p.Y - d.Grip.Y + d.Home.Height / 2;   // the lifted row's middle
        double top = d.Tops[0], bottom = d.Tops[n - 1] + d.Heights[n - 1];
        // a place scrolled out of sight isn't one: held a little above or below what's in sight (where the list
        // scrolls), it's the nearest place in sight
        var near = Mouse.GetPosition(FilesScroll);
        if (near.Y >= -EdgeReach && near.Y <= FilesScroll.ActualHeight + EdgeReach)
        {
            double seen = FilesScroll.TranslatePoint(new Point(0, 0), TabsList).Y;   // the top of what's in sight
            middle = Math.Clamp(middle, seen + d.H / 2, Math.Max(seen + d.H / 2, seen + FilesScroll.ActualHeight - d.H / 2));
        }
        if (d.Group != null)
        {
            bool over = p.X >= -ListSlop && p.X <= TabsList.ActualWidth + ListSlop && middle >= top - d.H / 2 && middle <= bottom - d.RunH + d.H / 2;
            return over ? (DropAt.List, GroupPlace(d, middle), false) : (DropAt.Nowhere, d.From, false);
        }
        if (p.X >= -ListSlop && p.X <= TabsList.ActualWidth + ListSlop && middle >= top - d.H / 2 && middle <= bottom + d.H / 2)
        {
            // over the middle of another file's own row (where it is now): the two would become a pair, the lifted file
            // on the half of that row under the mouse
            d.JoinRow = -1;
            if (d.Others.Count == 0 && p.X >= 0 && p.X <= TabsList.ActualWidth)
                for (int i = 0; i < n; i++)
                {
                    if (d.Units[i] is not DocumentTab other || other == d.Tab) continue;
                    double centre = d.Tops[i] + d.Targets[i] + d.Heights[i] / 2;
                    if (Math.Abs(middle - centre) >= d.Heights[i] * 0.25) continue;
                    d.JoinRow = i;
                    return (DropAt.Join, d.To, p.X < TabsList.ActualWidth / 2);
                }
            if (d.Pair != null)
            {
                double rowTop = d.Tops[d.From];
                if (middle >= rowTop && middle < rowTop + d.Heights[d.From])
                {
                    // over its own pair's row: over the other half the two swap sides; over its own half it stays put
                    // (carrying other picked files, it stays put either way)
                    bool overLeft = p.X < TabsList.ActualWidth / 2;
                    return (overLeft == (d.Pair.Left == d.Tab) || d.Others.Count > 0 ? DropAt.Nowhere : DropAt.Swap, d.From, false);
                }
                int at = 0;
                while (at < n && d.Tops[at] + d.Heights[at] / 2 < middle) at++;
                return (DropAt.List, at, false);
            }
            int to = d.From;
            for (int i = 0; i < n; i++)
            {
                if (i == d.From) continue;
                double rowMiddle = d.Tops[i] + d.Heights[i] / 2;
                if (i < d.From ? middle < rowMiddle : middle > rowMiddle) to += i < d.From ? -1 : 1;
            }
            return (DropAt.List, to, false);
        }
        // over the page: a file that isn't on screen opens on the half under the mouse (not several at once)
        if (_active != null && !_home && !IsShown(d.Tab) && d.Others.Count == 0 && d.Group == null && !MouseIsOver(TabsPanel))
        {
            var v = Mouse.GetPosition(ViewerHost);
            if (v.X >= 0 && v.Y >= 0 && v.X < ViewerHost.ActualWidth && v.Y < ViewerHost.ActualHeight)
                return (DropAt.Page, d.From, v.X < ViewerHost.ActualWidth / 2);
        }
        return (DropAt.Nowhere, d.From, false);
    }

    private static bool MouseIsOver(FrameworkElement el) =>
        el.IsVisible && new Rect(el.RenderSize).Contains(Mouse.GetPosition(el));

    /// <summary>Let go: the tabs change right away (the rows are rebuilt once everything has come to rest), and
    /// everything glides there: the lifted row into its gap or back to its place, or into the page it opened on.</summary>
    private void LandTab(TabDrag d)
    {
        d.Landing = true;
        EdgeScroll(false);
        ShowSplitPreview(null);
        ShowJoinMark(null);
        int n = d.Rows.Length;
        if (d.At == DropAt.List && d.Pair == null && d.To == d.From) d.At = DropAt.Nowhere;
        double pageShift = 0;   // let go over the page: the rows under its row close up (-) or make room for one (+)
        switch (d.At)
        {
            case DropAt.List when d.Group != null:
                MoveGroup(d);
                break;
            case DropAt.List when d.Others.Count > 0:
                MoveSelection(d);
                break;
            case DropAt.List when d.Pair == null:
            {
                var units = d.Units.ToList();
                units.RemoveAt(d.From);
                units.Insert(d.To, d.Tab);
                SetGroup(d.Tab, GroupAt(units, d.To));   // in a group's box, or out of it
                SetTabOrder(units);
                SyncGroupOrder();
                break;
            }
            case DropAt.List:
                PullOutOfPair(d);
                break;
            case DropAt.Swap:
                SwapSides(d.Pair!);
                break;
            case DropAt.Join:
                pageShift = d.Pair == null ? -d.H : 0;   // its own row goes (a pair's half: the other file keeps that row)
                JoinInList(d);
                break;
            case DropAt.Page:
                pageShift = (d.Pair != null, _split != null) switch
                {
                    (false, false) => -d.H,   // it joins the file on screen, in that file's row: its own row goes
                    (false, true) => 0,       // the file it replaces takes over its row
                    (true, false) => 0,       // its pair's row keeps the other file, and it joins the file on screen
                    (true, true) => d.H,      // the file it replaces gets a row of its own, after its pair's other file
                };
                OpenBeside(d.Tab, d.LeftSide);
                break;
        }

        for (int i = 0; i < n; i++)
            Glide(d, i, d.At switch { DropAt.List => GapShift(d, i), DropAt.Page or DropAt.Join => i > d.From ? pageShift : 0, _ => 0 }, LandTime, again: true);
        MakeRoom(d, d.At switch { DropAt.List => d.Group != null ? d.H - d.RunH : d.Pair != null ? d.H : 0, DropAt.Page or DropAt.Join => pageShift, _ => 0 }, LandTime, again: true);
        GlideOther(d, d.At == DropAt.Swap ? d.Home.X - d.OtherHome.X : 0, LandTime, again: true);
        EventHandler done = (_, _) => { if (_drag == d) FinishTabDrag(); };
        if (d.At is DropAt.Page or DropAt.Join)
        {
            // it sinks into the page it opened on (or the row it joined)
            Ease(d.Ghost, UIElement.OpacityProperty, 0, LandTime, done);
            Ease(d.Lift, ScaleTransform.ScaleXProperty, 0.92, LandTime);
            Ease(d.Lift, ScaleTransform.ScaleYProperty, 0.92, LandTime);
        }
        else
        {
            Rect to = d.At switch
            {
                DropAt.List when d.Group != null => ListSlot(GroupSlotTop(d)),
                DropAt.List => ListSlot(d.Pair != null
                    ? (d.To < n ? d.Tops[d.To] : d.Tops[n - 1] + d.Heights[n - 1])
                    : d.To > d.From ? d.Tops[d.To] + d.Heights[d.To] - d.H : d.Tops[d.To]),
                DropAt.Swap => d.OtherHome,
                _ => d.Home,
            };
            Ease(d.Move, TranslateTransform.XProperty, to.X, LandTime, done);
            Ease(d.Move, TranslateTransform.YProperty, to.Y, LandTime);
            Ease(d.Ghost, FrameworkElement.WidthProperty, to.Width, LandTime);
            Ease(d.Lift, ScaleTransform.ScaleXProperty, 1, LandTime);
            Ease(d.Lift, ScaleTransform.ScaleYProperty, 1, LandTime);
        }
        Ease(d.Shadow, DropShadowEffect.OpacityProperty, 0, LandTime);
    }

    /// <summary>A full-width place in the list, <paramref name="top"/> down from its top (DragLayer coordinates).</summary>
    private Rect ListSlot(double top) => new(TabsList.TranslatePoint(new Point(0, top), DragLayer), new Size(TabsList.ActualWidth, 1));

    /// <summary>One half of a pair's row let go elsewhere in the list: the pair comes apart, and that file gets a row
    /// of its own there. If the pair was on screen, the other file stays on screen, on its own.</summary>
    private void PullOutOfPair(TabDrag d)
    {
        var pair = d.Pair!;
        var stays = pair.Other(d.Tab);
        bool shown = _split == pair;
        _pairs.Remove(pair);
        var units = d.Units.ToList();
        units[d.From] = stays;
        units.Insert(d.To, d.Tab);
        SetGroup(d.Tab, GroupAt(units, d.To));
        SetTabOrder(units);
        SyncGroupOrder();
        if (!shown) return;
        ShowView(stays);
        if (_active != stays) Activate(stays);
    }

    /// <summary>Let go over the middle of another file's own row: the two become a pair, the lifted file on the half
    /// it was let go over, in the other file's group (a pair's files share one), and come on screen side by side. A
    /// half of a pair leaves its pair, whose other file keeps the pair's row.</summary>
    private void JoinInList(TabDrag d)
    {
        if (d.JoinRow < 0 || d.Units[d.JoinRow] is not DocumentTab other) return;
        var mine = d.Tab;
        var units = d.Units.ToList();
        if (d.Pair is { } old) { _pairs.Remove(old); units[d.From] = old.Other(mine); }
        else units.RemoveAt(d.From);
        int at = units.IndexOf(other);
        if (at < 0) return;   // (can't happen)
        SetGroup(mine, GroupOf(other));
        var pair = new SplitPair(d.LeftSide ? mine : other, d.LeftSide ? other : mine);
        units[at] = pair;
        _pairs.Add(pair);
        SetTabOrder(units);
        SyncGroupOrder();
        Activate(mine);
        _taskbar.Reorder(_tabs);
    }

    private Border? _joinMark;
    private Border? _joinHalf;
    private bool _joinOn, _joinLeft;

    /// <summary>Over the middle of another file's row: that row is outlined, and the half the lifted file would take
    /// is filled.</summary>
    private void ShowJoinMark(TabDrag? d)
    {
        if (d is not { At: DropAt.Join, JoinRow: >= 0 } || d.JoinRow >= d.Rows.Length)
        {
            if (_joinOn && _joinMark != null) Ease(_joinMark, UIElement.OpacityProperty, 0, GlideTime);
            _joinOn = false;
            return;
        }
        if (_joinMark == null)
        {
            _joinHalf = new Border { CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = new TranslateTransform() };
            _joinHalf.SetResourceReference(Border.BackgroundProperty, "B.AccentSoft");
            _joinMark = new Border { CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1.5), Padding = new Thickness(2), Child = _joinHalf, IsHitTestVisible = false, Opacity = 0 };
            _joinMark.SetResourceReference(Border.BorderBrushProperty, "B.Accent");
        }
        if (!DragLayer.Children.Contains(_joinMark)) DragLayer.Children.Insert(0, _joinMark);   // (under the lifted row)
        int i = d.JoinRow;
        double w = TabsList.ActualWidth, h = d.Heights[i];
        var at = TabsList.TranslatePoint(new Point(0, d.Tops[i] + d.Targets[i]), DragLayer);
        Canvas.SetLeft(_joinMark, at.X);
        Canvas.SetTop(_joinMark, at.Y);
        _joinMark.Width = w;
        _joinMark.Height = h;
        double half = Math.Max(0, (w - 3 - 4) / 2);   // (the outline and padding taken off)
        _joinHalf!.Width = half;
        var slide = (TranslateTransform)_joinHalf.RenderTransform;
        double x = d.LeftSide ? 0 : half;
        if (!_joinOn)
        {
            slide.BeginAnimation(TranslateTransform.XProperty, null);
            slide.X = x;
            Ease(_joinMark, UIElement.OpacityProperty, 1, LiftTime);
        }
        else if (_joinLeft != d.LeftSide) Ease(slide, TranslateTransform.XProperty, x, GlideTime);
        _joinOn = true;
        _joinLeft = d.LeftSide;
    }

    /// <summary>Everything has come to rest: the list gets fresh rows, already where the old ones came to rest.</summary>
    private void FinishTabDrag()
    {
        if (_drag is not { } d) return;
        var rest = RowsAtRest(d);
        double restHeight = TabsList.ActualHeight + TabsList.Margin.Bottom;
        EndTabDrag(d);
        BuildTabRows();
        GlideRowsFrom(rest, restHeight);
        _taskbar.Reorder(_tabs);
        // a peeking tabs panel that the mouse has left goes away now
        if (_tabsPeek && !TabsPanel.IsMouseOver && !EdgeBars.IsMouseOver) { _tabsPeek = false; ApplyChrome(); }
    }

    /// <summary>What a row of the list shows, to find it again among fresh rows: its file (a pair's row: either of its
    /// two files), or which group's first or last row it is.</summary>
    private static object[] RowKeys(object item) => item switch
    {
        TabRow r => new object[] { r.Tab },
        PairRow p => new object[] { p.Pair.Left, p.Pair.Right },
        GroupHead h => new object[] { (h.Group, true) },
        GroupEnd e => new object[] { (e.Group, false) },
        LooseHead => new object[] { "loose" },
        _ => Array.Empty<object>(),
    };

    /// <summary>Where each row is now (its top in the list, wherever it has glided). After a drag, the lifted file is
    /// where it has just landed.</summary>
    private Dictionary<object, double> RowsAtRest(TabDrag? d)
    {
        object? lifted = d == null ? null : d.Group != null ? (d.Group, true) : d.Tab;
        var at = new Dictionary<object, double>();
        for (int i = 0; i < TabsList.Items.Count; i++)
        {
            if (d?.Group != null && i > d.From && i <= d.GroupEnd) continue;   // (a lifted group's files: they fade in where it lands)
            if (TabsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement row) continue;
            double top = row.TranslatePoint(new Point(0, 0), TabsList).Y;
            foreach (var key in RowKeys(TabsList.Items[i]))
                if (!Equals(key, lifted)) at[key] = top;
        }
        if (lifted != null && d!.At is not (DropAt.Page or DropAt.Join)) at[lifted] = DragLayer.TranslatePoint(new Point(0, d.Move.Y), TabsList).Y;
        return at;
    }

    /// <summary>The fresh rows start where the old ones came to rest and glide to their places, so nothing jumps when the
    /// list is rebuilt: when a group's box loses its last open file, say, it goes, and the rows under it close up.</summary>
    private void GlideRowsFrom(Dictionary<object, double> rest, double restHeight)
    {
        TabsList.UpdateLayout();
        bool moved = false;
        for (int i = 0; i < TabsList.Items.Count; i++)
        {
            if (TabsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement row) continue;
            double? was = null;
            foreach (var key in RowKeys(TabsList.Items[i]))
                if (rest.TryGetValue(key, out var t)) { was = t; break; }
            if (was is not double top)
            {
                // a row that wasn't there (a new group's first or last row): it fades in
                if (rest.Count > 0) row.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, GlideTime));
                continue;
            }
            double off = top - row.TranslatePoint(new Point(0, 0), TabsList).Y;
            if (Math.Abs(off) < 0.5) continue;
            var shift = new TranslateTransform(0, off);
            row.RenderTransform = shift;
            Ease(shift, TranslateTransform.YProperty, 0, GlideTime);
            moved = true;
        }
        double room = restHeight - TabsList.ActualHeight;   // what's under the list moves along with the rows
        if (Math.Abs(room) >= 0.5)
        {
            TabsList.BeginAnimation(FrameworkElement.MarginProperty, new ThicknessAnimation(new Thickness(0, 0, 0, room), new Thickness(0), GlideTime)
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            moved = true;
        }
        if (!moved) return;
        FollowRowsWithBoxes(true);   // (the boxes go with the rows)
        int glide = ++_glides;
        var stop = new System.Windows.Threading.DispatcherTimer { Interval = GlideTime.TimeSpan + TimeSpan.FromMilliseconds(40) };
        stop.Tick += (_, _) => { stop.Stop(); if (_drag == null && glide == _glides) FollowRowsWithBoxes(false); };
        stop.Start();
    }

    private int _glides;   // (the latest glide stops the boxes following the rows)

    private void EndTabDrag(TabDrag d)
    {
        _drag = null;
        if (d.Group != null && _boxes.TryGetValue(d.Group, out var box)) box.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, GlideTime));
        EdgeScroll(false);
        FollowRowsWithBoxes(false);
        DragLayer.Children.Remove(d.Ghost);
        TabsList.BeginAnimation(FrameworkElement.MarginProperty, null);
        TabsList.Margin = new Thickness(0);
        ShowSplitPreview(null);
        ShowJoinMark(null);
    }

    /// <summary>Esc mid-drag: the tab flies back to its place, and nothing changes.</summary>
    private void PutTabBack()
    {
        if (_drag is not { Landing: false } d) return;
        d.At = DropAt.Nowhere;
        d.LetGo = true;
        TabsList.ReleaseMouseCapture();   // → LandTab
    }

    /// <summary>A tab came or went mid-drag: the drag stops on the spot (the caller rebuilds the list).</summary>
    private void DropTabDrag()
    {
        if (_drag is not { } d) return;
        EndTabDrag(d);
        if (TabsList.IsMouseCaptured) TabsList.ReleaseMouseCapture();
    }

    private bool _previewOn, _previewLeft;

    /// <summary>While a file is held over the page: the half it would open on, tinted, with the file's name.</summary>
    private void ShowSplitPreview(TabDrag? d)
    {
        if (d == null)
        {
            if (_previewOn) { _previewOn = false; Ease(SplitPreview, UIElement.OpacityProperty, 0, GlideTime); }
            return;
        }
        double half = ViewerHost.ActualWidth / 2;
        SplitPreview.Width = Math.Max(0, half - 15);   // 10 from the edge, 10 between the halves
        SplitPreviewText.Text = d.Tab.Name;
        SplitPreview.Visibility = Visibility.Visible;
        double x = d.LeftSide ? 0 : half - 5;
        if (!_previewOn)
        {
            SplitPreviewShift.BeginAnimation(TranslateTransform.XProperty, null);
            SplitPreviewShift.X = x;
            Ease(SplitPreview, UIElement.OpacityProperty, 1, LiftTime);
        }
        else if (_previewLeft != d.LeftSide) Ease(SplitPreviewShift, TranslateTransform.XProperty, x, GlideTime);
        _previewOn = true;
        _previewLeft = d.LeftSide;
    }

    private static void Glide(TabDrag d, int i, double target, Duration time, bool again = false)
    {
        if (d.Targets[i] == target && !again) return;
        d.Targets[i] = target;
        Ease(d.Shifts[i], TranslateTransform.YProperty, target, time);
    }

    /// <summary>Room under the list (negative: the list closes up), so what's below it moves along with the rows.</summary>
    private void MakeRoom(TabDrag d, double room, Duration time, bool again = false)
    {
        if (d.RoomTarget == room && !again) return;
        d.RoomTarget = room;
        TabsList.BeginAnimation(FrameworkElement.MarginProperty,
            new ThicknessAnimation(new Thickness(0, 0, 0, room), time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private static void GlideOther(TabDrag d, double x, Duration time, bool again = false)
    {
        if (d.OtherShift == null || (d.OtherTarget == x && !again)) return;
        d.OtherTarget = x;
        Ease(d.OtherShift, TranslateTransform.XProperty, x, time);
    }

    private static void Ease(IAnimatable target, DependencyProperty property, double to, Duration time, EventHandler? done = null)
    {
        var a = new DoubleAnimation(to, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        if (done != null) a.Completed += done;
        target.BeginAnimation(property, a);
    }
}
