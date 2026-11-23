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
// be let go over the other half (the two swap sides) or elsewhere in the list (the pair comes apart).
// The tabs change as soon as it's let go; the list's rows are rebuilt once everything has come to rest.
public partial class MainWindow
{
    private static readonly Duration LiftTime = new(TimeSpan.FromMilliseconds(140));
    private static readonly Duration GlideTime = new(TimeSpan.FromMilliseconds(240));
    private static readonly Duration LandTime = new(TimeSpan.FromMilliseconds(260));
    private const double LiftScale = 1.03;
    private const double ListSlop = 30;   // how far beside the list a row still counts as over it

    private enum DropAt { Nowhere, List, Swap, Page }

    private DocumentTab? _pressedTab;   // pressed, not dragged (yet)
    private Point _pressedAt;
    private TabDrag? _drag;             // the drag under way, until it has come to rest

    private sealed class TabDrag
    {
        public required DocumentTab Tab { get; init; }
        public required SplitPair? Pair { get; init; }          // lifted from this pair's row (one half of it)
        public required List<DocumentTab> Order { get; init; }  // the tabs when it was lifted (to notice one coming or going)
        public required List<object> Units { get; init; }      // the list's rows then: a DocumentTab or a SplitPair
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
        public required ContentPresenter Ghost { get; init; }  // the lifted row, floating over the window
        public required TranslateTransform Move { get; init; }
        public required ScaleTransform Lift { get; init; }
        public required DropShadowEffect Shadow { get; init; }
        public required Vector Grip { get; init; }             // where the mouse holds it, from its corner
        public required Rect Home { get; init; }               // where it was lifted from (DragLayer coordinates)
        public DropAt At;
        public int To;                                         // the gap in the list (At == List)
        public bool LeftSide;                                  // the half of the page (At == Page)
        public bool LetGo;                                     // the mouse button came up (not: the window lost the mouse)
        public bool Landing;
        public double H => Heights[From];
    }

    private void InitTabDrag()
    {
        TabsList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _pressedTab = _drag == null ? RowAt(e.OriginalSource as DependencyObject)?.Tab : null;   // (while one lands, a press is a plain click)
            _pressedAt = e.GetPosition(TabsList);
        };
        TabsList.PreviewMouseMove += (_, e) =>
        {
            if (_drag is { Landing: false } d)
            {
                // the button came up somewhere we didn't hear about: let go there
                if (e.LeftButton != MouseButtonState.Pressed) { d.LetGo = true; TabsList.ReleaseMouseCapture(); }
                else FollowMouse(d, e);
                e.Handled = true;
                return;
            }
            if (_pressedTab is not { } tab) return;
            if (e.LeftButton != MouseButtonState.Pressed) { _pressedTab = null; return; }
            if ((e.GetPosition(TabsList) - _pressedAt).Length < 6) return;
            _pressedTab = null;
            // Takes the press from the row's button, so letting go doesn't open or close a tab. The button's
            // LostMouseCapture bubbles up to TabsList as this happens, so the drag must only exist once the capture
            // is ours (in 2.05 that bubbled event ended the drag at once and left TabsList holding the mouse for good).
            if (!TabsList.CaptureMouse()) return;
            if (!LiftTab(tab)) { TabsList.ReleaseMouseCapture(); return; }
            FollowMouse(_drag!, e);
            e.Handled = true;
        };
        TabsList.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_drag is { Landing: false } d) { e.Handled = true; d.LetGo = true; TabsList.ReleaseMouseCapture(); }
            else _pressedTab = null;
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
        var units = TabUnits();
        var pair = PairOf(tab);
        int from = units.IndexOf(pair != null ? pair : tab);
        int n = units.Count;
        if (from < 0) return false;
        var rows = new FrameworkElement[n];
        var tops = new double[n];
        var heights = new double[n];
        var shifts = new TranslateTransform[n];
        for (int i = 0; i < n; i++)
        {
            if (TabsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement row) return false;
            rows[i] = row;
            tops[i] = row.TranslatePoint(new Point(0, 0), TabsList).Y;
            heights[i] = row.ActualHeight;
        }
        var source = pair == null ? rows[from] : FindHalf(rows[from], tab);
        var other = pair == null ? null : FindHalf(rows[from], pair.Other(tab));
        if (source == null || (pair != null && other == null)) return false;
        for (int i = 0; i < n; i++) rows[i].RenderTransform = shifts[i] = new TranslateTransform();
        TranslateTransform? otherShift = null;
        if (other != null) other.RenderTransform = otherShift = new TranslateTransform();

        var home = new Rect(source.TranslatePoint(new Point(0, 0), DragLayer), source.RenderSize);
        var lift = new ScaleTransform(1, 1);
        var move = new TranslateTransform(home.X, home.Y);
        var shadow = new DropShadowEffect { Color = Colors.Black, Direction = 270, ShadowDepth = 4, BlurRadius = 16, Opacity = 0 };
        var ghost = new ContentPresenter
        {
            Content = new TabRow { Tab = tab, Dragged = true },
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
            Tab = tab, Pair = pair, Order = _tabs.ToList(), Units = units, From = from,
            Rows = rows, Tops = tops, Heights = heights, Shifts = shifts, Targets = new double[n],
            Source = source, OtherShift = otherShift,
            OtherHome = other == null ? Rect.Empty : new Rect(other.TranslatePoint(new Point(0, 0), DragLayer), other.RenderSize),
            Ghost = ghost, Move = move, Lift = lift, Shadow = shadow,
            Grip = TabsList.TranslatePoint(_pressedAt, DragLayer) - home.TopLeft, Home = home, To = from,
        };
        Ease(lift, ScaleTransform.ScaleXProperty, LiftScale, LiftTime);
        Ease(lift, ScaleTransform.ScaleYProperty, LiftScale, LiftTime);
        Ease(shadow, DropShadowEffect.OpacityProperty, 0.3, LiftTime);
        return true;
    }

    /// <summary>The lifted row follows the mouse; the rows make room where it would land, and the page shows the half
    /// it would open on.</summary>
    private void FollowMouse(TabDrag d, MouseEventArgs e)
    {
        var m = e.GetPosition(DragLayer);
        d.Move.X = m.X - d.Grip.X;
        d.Move.Y = m.Y - d.Grip.Y;
        (d.At, d.To, d.LeftSide) = DropTarget(d, e);
        for (int i = 0; i < d.Rows.Length; i++) Glide(d, i, d.At == DropAt.List ? GapShift(d, i) : 0, GlideTime);
        MakeRoom(d, d.At == DropAt.List && d.Pair != null ? d.H : 0, GlideTime);
        GlideOther(d, d.At == DropAt.Swap ? d.Home.X - d.OtherHome.X : 0, GlideTime);
        ShowSplitPreview(d.At == DropAt.Page ? d : null);
    }

    /// <summary>How far row <paramref name="i"/> moves to open the gap at d.To.</summary>
    private static double GapShift(TabDrag d, int i)
    {
        if (d.Pair != null) return i >= d.To ? d.H : 0;   // a row coming in: the rows from the gap down move down
        if (i > d.From && i <= d.To) return -d.H;           // its own row moved down: the rows it passed move up
        if (i < d.From && i >= d.To) return d.H;            // ... or up: they move down
        return 0;
    }

    /// <summary>Where the lifted row would go if let go now.</summary>
    private (DropAt, int, bool) DropTarget(TabDrag d, MouseEventArgs e)
    {
        int n = d.Rows.Length;
        var p = e.GetPosition(TabsList);
        double middle = p.Y - d.Grip.Y + d.Home.Height / 2;   // the lifted row's middle
        double top = d.Tops[0], bottom = d.Tops[n - 1] + d.Heights[n - 1];
        if (p.X >= -ListSlop && p.X <= TabsList.ActualWidth + ListSlop && middle >= top - d.H / 2 && middle <= bottom + d.H / 2)
        {
            if (d.Pair != null)
            {
                double rowTop = d.Tops[d.From];
                if (middle >= rowTop && middle < rowTop + d.Heights[d.From])
                {
                    // over its own pair's row: over the other half the two swap sides; over its own half it stays put
                    bool overLeft = p.X < TabsList.ActualWidth / 2;
                    return (overLeft == (d.Pair.Left == d.Tab) ? DropAt.Nowhere : DropAt.Swap, d.From, false);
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
        // over the page: a file that isn't on screen opens on the half under the mouse
        if (_active != null && !_home && !IsShown(d.Tab) && !MouseIsOver(TabsPanel, e))
        {
            var v = e.GetPosition(ViewerHost);
            if (v.X >= 0 && v.Y >= 0 && v.X < ViewerHost.ActualWidth && v.Y < ViewerHost.ActualHeight)
                return (DropAt.Page, d.From, v.X < ViewerHost.ActualWidth / 2);
        }
        return (DropAt.Nowhere, d.From, false);
    }

    private static bool MouseIsOver(FrameworkElement el, MouseEventArgs e) =>
        el.IsVisible && new Rect(el.RenderSize).Contains(e.GetPosition(el));

    /// <summary>Let go: the tabs change right away (the rows are rebuilt once everything has come to rest), and
    /// everything glides there: the lifted row into its gap or back to its place, or into the page it opened on.</summary>
    private void LandTab(TabDrag d)
    {
        d.Landing = true;
        ShowSplitPreview(null);
        int n = d.Rows.Length;
        if (d.At == DropAt.List && d.Pair == null && d.To == d.From) d.At = DropAt.Nowhere;
        double pageShift = 0;   // let go over the page: the rows under its row close up (-) or make room for one (+)
        switch (d.At)
        {
            case DropAt.List when d.Pair == null:
            {
                var units = d.Units.ToList();
                units.RemoveAt(d.From);
                units.Insert(d.To, d.Tab);
                SetTabOrder(units);
                break;
            }
            case DropAt.List:
                PullOutOfPair(d);
                break;
            case DropAt.Swap:
                SwapSides(d.Pair!);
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
            Glide(d, i, d.At switch { DropAt.List => GapShift(d, i), DropAt.Page => i > d.From ? pageShift : 0, _ => 0 }, LandTime, again: true);
        MakeRoom(d, d.At switch { DropAt.List => d.Pair != null ? d.H : 0, DropAt.Page => pageShift, _ => 0 }, LandTime, again: true);
        GlideOther(d, d.At == DropAt.Swap ? d.Home.X - d.OtherHome.X : 0, LandTime, again: true);
        EventHandler done = (_, _) => { if (_drag == d) FinishTabDrag(); };
        if (d.At == DropAt.Page)
        {
            // it sinks into the page it opened on
            Ease(d.Ghost, UIElement.OpacityProperty, 0, LandTime, done);
            Ease(d.Lift, ScaleTransform.ScaleXProperty, 0.92, LandTime);
            Ease(d.Lift, ScaleTransform.ScaleYProperty, 0.92, LandTime);
        }
        else
        {
            Rect to = d.At switch
            {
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
        SetTabOrder(units);
        if (!shown) return;
        ShowView(stays);
        if (_active != stays) Activate(stays);
    }

    /// <summary>Everything has come to rest: the list gets fresh rows, already where the old ones came to rest.</summary>
    private void FinishTabDrag()
    {
        if (_drag is not { } d) return;
        EndTabDrag(d);
        BuildTabRows();
        _taskbar.Reorder(_tabs);
        // a peeking tabs panel that the mouse has left goes away now
        if (_tabsPeek && !TabsPanel.IsMouseOver && !EdgeBars.IsMouseOver) { _tabsPeek = false; ApplyChrome(); }
    }

    private void EndTabDrag(TabDrag d)
    {
        _drag = null;
        DragLayer.Children.Remove(d.Ghost);
        TabsList.BeginAnimation(FrameworkElement.MarginProperty, null);
        TabsList.Margin = new Thickness(0);
        ShowSplitPreview(null);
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
