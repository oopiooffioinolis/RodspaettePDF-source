using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Rodspaette.App;

// The floating tool bar. Drag it anywhere; near an edge of the reading area (in split view, of either half) a light blue
// target appears, and letting go inside it docks the tool bar there: lying along the top or bottom, upright along the
// left or right. The Home button puts it back in its default spot: lying, at the bottom in the middle; upright, at the
// right edge in the middle (in split view, of its half). In split view it is "disloyal": its buttons work on the half it
// mostly sits over, and sitting across the line between the halves, on the active side. The keys and the side panel
// always work on the active side. Docked Look up opens above or below a lying tool bar, and left (or, with no room
// there, right) of an upright one, and moves to the other side as the tool bar is dragged to where it no longer fits.
public partial class MainWindow
{
    private enum ToolbarEdge { Bottom, Top, Left, Right }

    private const double ToolbarToEdge = 18;
    private const double TargetReach = 110, TargetThickness = 64, TargetInset = 10;

    private ToolbarEdge _tbEdge = ToolbarEdge.Bottom;
    private int _tbHalf;            // split view: 0 the whole reading area, 1 the left half, 2 the right half
    private int _tbHalfApplied;     // the half the tool bar is laid out in now (0 whenever there's no split)
    private bool _tbDrag, _tbMoved, _tbLetGo;
    private Point _tbStart;
    private Vector _tbOrigin;
    private (int half, ToolbarEdge edge, Rect area)? _tbTarget;   // shown while dragging near an edge
    private bool _toolbarCompact;
    private bool _toolbarWide;      // grown to a useful length while Look up is open in it
    private double _wideTarget;     // that length
    private bool? _tbTurned;        // the direction the buttons are laid out in (true: upright)
    private readonly Dictionary<FrameworkElement, (double w, double h, Thickness m, HorizontalAlignment ha)> _tbLying = new();
    private DocumentTab? _toolbarSide;   // split view: the half the tool bar mostly sits over (null: across the line)

    private bool ToolbarUpright => _tbEdge is ToolbarEdge.Left or ToolbarEdge.Right;
    private DependencyProperty ToolbarLength => ToolbarUpright ? HeightProperty : WidthProperty;
    private static double Along(Size s, bool upright) => upright ? s.Height : s.Width;

    /// <summary>The file the tool bar works on: in split view the half it mostly sits over, otherwise (and when it sits
    /// across the line) the active file.</summary>
    private DocumentTab? ToolbarTab => _toolbarSide != null && _split?.Has(_toolbarSide) == true ? _toolbarSide : _active;

    // ---------------------------------------------------------------- placing

    /// <summary>The reading area (0) or one half of the split view (1 left, 2 right), in ViewerHost coordinates,
    /// as the tool bar's layer has it laid out now.</summary>
    private Rect HalfRect(int half)
    {
        double w = ViewerHost.ActualWidth, h = ViewerHost.ActualHeight;
        if (half == 0) return new Rect(0, 0, w, h);
        double left = ToolbarLayer.ColumnDefinitions[0].ActualWidth, right = ToolbarLayer.ColumnDefinitions[2].ActualWidth;
        return half == 1 ? new Rect(0, 0, left, h) : new Rect(Math.Max(0, w - right), 0, right, h);
    }

    /// <summary>Puts the tool bar against its edge (of its half, in split view), turned to match.</summary>
    private void ApplyToolbarPlace()
    {
        _tbHalfApplied = _split != null ? _tbHalf : 0;
        Grid.SetColumn(Toolbar, _tbHalfApplied == 2 ? 2 : 0);
        Grid.SetColumnSpan(Toolbar, _tbHalfApplied == 0 ? 3 : 1);
        Toolbar.HorizontalAlignment = _tbEdge switch
        {
            ToolbarEdge.Left => HorizontalAlignment.Left, ToolbarEdge.Right => HorizontalAlignment.Right, _ => HorizontalAlignment.Center,
        };
        Toolbar.VerticalAlignment = _tbEdge switch
        {
            ToolbarEdge.Top => VerticalAlignment.Top, ToolbarEdge.Bottom => VerticalAlignment.Bottom, _ => VerticalAlignment.Center,
        };
        Toolbar.Margin = _tbEdge switch
        {
            ToolbarEdge.Top => new Thickness(0, ToolbarToEdge, 0, 0),
            ToolbarEdge.Left => new Thickness(ToolbarToEdge, 0, 0, 0),
            ToolbarEdge.Right => new Thickness(0, 0, ToolbarToEdge, 0),
            _ => new Thickness(0, 0, 0, ToolbarToEdge),
        };
        TurnToolbar(ToolbarUpright);
        // Home centres the tool bar on the edge it is on; its icon is a line along that edge
        HomeButton.ToolTip = $"Move the toolbar back to the middle of the {_tbEdge.ToString().ToLowerInvariant()} edge";
        if (HomeButton.Content is IconView icon)
            icon.Data = _tbEdge switch
            {
                ToolbarEdge.Top => "M5 5h14", ToolbarEdge.Left => "M5 5v14", ToolbarEdge.Right => "M19 5v14", _ => "M5 19h14",
            };
    }

    /// <summary>Lays the buttons out in a row (lying) or a column (upright): the separators and the buttons that aren't
    /// square turn with them, and the margins between them follow.</summary>
    private void TurnToolbar(bool upright)
    {
        if (_tbTurned == upright) return;
        _tbTurned = upright;
        var direction = upright ? Orientation.Vertical : Orientation.Horizontal;
        ToolbarButtons.Orientation = ToolbarRest.Orientation = ToolGroup.Orientation = direction;
        var all = ToolbarButtons.Children.OfType<FrameworkElement>()
            .Concat(ToolbarRest.Children.OfType<FrameworkElement>())
            .Concat(ToolGroup.Children.OfType<FrameworkElement>());
        foreach (var el in all)
        {
            if (el == ToolbarRest || el == ToolGroup) continue;
            if (!_tbLying.TryGetValue(el, out var lying)) _tbLying[el] = lying = (el.Width, el.Height, el.Margin, el.HorizontalAlignment);
            var (w, h, m, ha) = lying;
            // separators and the zoom and bookmark buttons turn; the page box and the zoom percentage keep their shape
            if (el is not TextBox && el != ZoomLabel && !double.IsNaN(w) && !double.IsNaN(h))
            {
                el.Width = upright ? h : w;
                el.Height = upright ? w : h;
            }
            el.Margin = upright ? new Thickness(m.Top, m.Left, m.Bottom, m.Right) : m;
            el.HorizontalAlignment = upright ? HorizontalAlignment.Center : ha;
        }
        ZoomLabel.Height = upright ? 30 : 40;
        ZoomLabel.MinWidth = upright ? 46 : 58;
        PageCountText.TextAlignment = TextAlignment.Center;
        ResetFold();
        ShowPageNumber(ToolbarTab);   // (upright, the place in the file goes under the page box)
    }

    /// <summary>The tool bar's border and padding, on each side.</summary>
    private double ToolbarInset => Toolbar.BorderThickness.Top + Toolbar.Padding.Top;

    /// <summary>The tool bar's length as its buttons have it now (folded on the home page). Worked out from the buttons, not
    /// from the tool bar itself, which also holds Look up's rooms: a room still open from before the tool bar turned would
    /// count towards its length (before 3.04 that made a turned page far wider than its tool bar).</summary>
    private double ToolbarNaturalLength() =>
        (ToolbarUpright ? ToolbarButtons.ActualHeight : ToolbarButtons.ActualWidth) + 2 * ToolbarInset;

    /// <summary>The tool bar's length while Look up is open in it.</summary>
    private double ToolbarWideLength() => Math.Max(ToolbarNaturalLength(), ToolbarLookLength());

    /// <summary>The tool bar's outline without any opened room, in ViewerHost coordinates (forLookUp: at the length it
    /// has while Look up is open in it, as it also has while Look up is open); null while it is hidden.</summary>
    private Rect? ToolbarOutline(bool forLookUp = false)
    {
        if (Toolbar.Visibility != Visibility.Visible || Toolbar.ActualWidth <= 0) return null;
        bool up = ToolbarUpright;
        double across = (up ? ToolbarButtons.ActualWidth : ToolbarButtons.ActualHeight) + 2 * ToolbarInset;
        double length = forLookUp || _toolbarWide ? ToolbarWideLength() : ToolbarNaturalLength();
        double tw = up ? across : length, th = up ? length : across;
        var r = HalfRect(_tbHalfApplied);
        var m = Toolbar.Margin;
        double x = Toolbar.HorizontalAlignment switch
        {
            HorizontalAlignment.Left => r.Left + m.Left,
            HorizontalAlignment.Right => r.Right - m.Right - tw,
            _ => r.Left + (r.Width - tw) / 2,
        };
        double y = Toolbar.VerticalAlignment switch
        {
            VerticalAlignment.Top => r.Top + m.Top,
            VerticalAlignment.Bottom => r.Bottom - m.Bottom - th,
            _ => r.Top + (r.Height - th) / 2,
        };
        x += (double)ToolbarShift.GetAnimationBaseValue(TranslateTransform.XProperty);
        y += (double)ToolbarShift.GetAnimationBaseValue(TranslateTransform.YProperty);
        return new Rect(x, y, tw, th);
    }

    /// <summary>Moves the tool bar from its spot on its edge, keeping it inside the reading area.</summary>
    private void SetToolbarOffset(double x, double y)
    {
        double w = ViewerHost.ActualWidth, h = ViewerHost.ActualHeight;
        if (w > 0 && ToolbarOutline() is Rect now)
        {
            double bx = now.X - (double)ToolbarShift.GetAnimationBaseValue(TranslateTransform.XProperty);
            double by = now.Y - (double)ToolbarShift.GetAnimationBaseValue(TranslateTransform.YProperty);
            x = Math.Clamp(x, 4 - bx, Math.Max(4 - bx, w - 4 - now.Width - bx));
            y = Math.Clamp(y, 4 - by, Math.Max(4 - by, h - 4 - now.Height - by));
        }
        ToolbarShift.X = x;
        ToolbarShift.Y = y;
        UpdateToolbarSide();       // (first: Look up keeps to the half the tool bar works on)
        SyncWideLength(TimeSpan.FromMilliseconds(120));
        _lookUp?.Reposition();
    }

    /// <summary>The part of the reading area the tool bar works on: in split view the half it mostly sits over (the whole
    /// reading area while it sits across the line). Look up keeps to it, as if that half were a screen of its own.</summary>
    private Rect ToolbarArea() =>
        _split != null && _toolbarSide != null ? HalfRect(_toolbarSide == _split.Left ? 1 : 2) : HalfRect(0);

    /// <summary>Where the tool bar has to move for a room this big on that side to leave its buttons where they are:
    /// not at all if it's anchored at that side's far edge, the whole room if at the near one, half if centred.</summary>
    private Vector ToolbarRoomShift(RoomSide side, double room)
    {
        double ax = Toolbar.HorizontalAlignment switch { HorizontalAlignment.Left => 0, HorizontalAlignment.Right => 1, _ => 0.5 };
        double ay = Toolbar.VerticalAlignment switch { VerticalAlignment.Top => 0, VerticalAlignment.Bottom => 1, _ => 0.5 };
        return side switch
        {
            RoomSide.Above => new Vector(0, -(1 - ay) * room),
            RoomSide.Below => new Vector(0, ay * room),
            RoomSide.Left => new Vector(-(1 - ax) * room, 0),
            _ => new Vector(ax * room, 0),
        };
    }

    // ---------------------------------------------------------------- dragging and docking

    private void Toolbar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // buttons and the page box handle their own clicks, so this only fires on the toolbar's background
        _tbDrag = true;
        _tbMoved = _tbLetGo = false;
        _tbStart = e.GetPosition(ViewerHost);
        ToolbarShift.BeginAnimation(TranslateTransform.XProperty, null);
        ToolbarShift.BeginAnimation(TranslateTransform.YProperty, null);
        _tbOrigin = new Vector(ToolbarShift.X, ToolbarShift.Y);
        Toolbar.CaptureMouse();
        e.Handled = true;
    }

    private void Toolbar_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_tbDrag) return;
        var p = e.GetPosition(ViewerHost);
        var d = p - _tbStart;
        if (!_tbMoved && d.Length < 3) return;
        _tbMoved = true;
        Mouse.OverrideCursor = Cursors.SizeAll;
        SetToolbarOffset(_tbOrigin.X + d.X, _tbOrigin.Y + d.Y);
        ShowToolbarTarget(ToolbarTargetNear(p), p);
    }

    private void Toolbar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_tbDrag) return;
        _tbLetGo = true;
        Toolbar.ReleaseMouseCapture();
    }

    private void Toolbar_LostMouseCapture(object sender, MouseEventArgs e)
    {
        // LostMouseCapture bubbles: only the toolbar's own loss ends a toolbar drag (see InitTabDrag)
        if (!_tbDrag || !ReferenceEquals(e.OriginalSource, Toolbar)) return;
        _tbDrag = false;
        Mouse.OverrideCursor = null;
        var p = Mouse.GetPosition(ViewerHost);
        var target = _tbTarget;
        ShowToolbarTarget(null, p);
        if (_tbMoved && _tbLetGo && target is { } t && t.area.Contains(p)) DockToolbar(t.half, t.edge, p);
        else if (_tbMoved) SaveToolbarPlace();
        UpdateToolbarGlass();
    }

    /// <summary>The edge the mouse is near while the tool bar is dragged (of the half under it, in split view), with
    /// the target area along it; null when it isn't near one.</summary>
    private (int half, ToolbarEdge edge, Rect area)? ToolbarTargetNear(Point p)
    {
        int half = 0;
        if (_split != null) half = HalfRect(1).Contains(p) ? 1 : HalfRect(2).Contains(p) ? 2 : -1;
        if (half < 0) return null;   // on the line between the halves
        var r = HalfRect(half);
        if (!r.Contains(p)) return null;
        double dl = p.X - r.Left, dr = r.Right - p.X, dt = p.Y - r.Top, db = r.Bottom - p.Y;
        double near = Math.Min(Math.Min(dl, dr), Math.Min(dt, db));
        if (near > TargetReach) return null;
        var edge = near == dr ? ToolbarEdge.Right : near == dl ? ToolbarEdge.Left : near == db ? ToolbarEdge.Bottom : ToolbarEdge.Top;
        double t = TargetThickness, i = TargetInset, tall = Math.Max(0, r.Height - 2 * i), wide = Math.Max(0, r.Width - 2 * i);
        var area = edge switch
        {
            ToolbarEdge.Right => new Rect(r.Right - i - t, r.Top + i, t, tall),
            ToolbarEdge.Left => new Rect(r.Left + i, r.Top + i, t, tall),
            ToolbarEdge.Top => new Rect(r.Left + i, r.Top + i, wide, t),
            _ => new Rect(r.Left + i, r.Bottom - i - t, wide, t),
        };
        return (half, edge, area);
    }

    /// <summary>Shows the light blue target (null: hides it). It's brighter while the mouse is inside it, where letting
    /// go docks the tool bar.</summary>
    private void ShowToolbarTarget((int half, ToolbarEdge edge, Rect area)? target, Point mouse)
    {
        var old = _tbTarget;
        _tbTarget = target;
        if (target is not { } t)
        {
            if (old != null) ToolbarTarget.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(140)));
            return;
        }
        ToolbarTarget.Visibility = Visibility.Visible;
        ToolbarTarget.Margin = new Thickness(t.area.Left, t.area.Top, 0, 0);
        ToolbarTarget.Width = t.area.Width;
        ToolbarTarget.Height = t.area.Height;
        double want = t.area.Contains(mouse) ? 1.0 : 0.45;
        if (old == null || Math.Abs(ToolbarTarget.Opacity - want) > 0.01)
            ToolbarTarget.BeginAnimation(OpacityProperty, new DoubleAnimation(want, TimeSpan.FromMilliseconds(old == null ? 160 : 100)));
    }

    /// <summary>Let go inside a target: the tool bar docks against that edge (of that half), turned to match, and glides
    /// there. Along the edge it stays where it was (turning, it centres on the mouse). Look up docked in a tool bar that
    /// turns folds away first, with its room, and opens again the new way once the tool bar is in place, so the page and
    /// the tool bar grow to the same length (3.04).</summary>
    private void DockToolbar(int half, ToolbarEdge edge, Point mouse)
    {
        var before = ToolbarOutline();
        bool turns = (edge is ToolbarEdge.Left or ToolbarEdge.Right) != ToolbarUpright;
        bool reopen = turns && _lookUp?.IsDocked == true;
        if (reopen) _lookUp!.CloseNow();   // (its room shuts and the tool bar goes back to the length of its buttons)
        _tbEdge = edge;
        _tbHalf = _split != null ? half : 0;
        ToolbarShift.X = ToolbarShift.Y = 0;
        ApplyToolbarPlace();
        ViewerHost.UpdateLayout();
        if (ToolbarOutline() is Rect home)
        {
            var at = !turns && before is Rect b ? new Point(b.Left + b.Width / 2, b.Top + b.Height / 2) : mouse;
            if (ToolbarUpright) SetToolbarOffset(0, at.Y - (home.Top + home.Height / 2));
            else SetToolbarOffset(at.X - (home.Left + home.Width / 2), 0);
        }
        if (reopen)
        {
            _lookUp!.Open(null, mouse);   // the same page, beside or above the turned tool bar
            SetToolbarOffset((double)ToolbarShift.GetAnimationBaseValue(TranslateTransform.XProperty),
                             (double)ToolbarShift.GetAnimationBaseValue(TranslateTransform.YProperty));   // inside, at its Look up length
        }
        SaveToolbarPlace();
        if (_lookUp?.IsDocked != true) GlideToolbarFrom(before, turns);
    }

    private void HomeButton_Click(object sender, RoutedEventArgs e) => ResetToolbar();

    /// <summary>Home: back to the middle of the edge it is on, which it keeps (since 3.06; it used to go to the bottom, or to
    /// the right edge when upright). In split view, of the half it sits over (sitting across the line, of the whole reading
    /// area).</summary>
    private void ResetToolbar()
    {
        var before = ToolbarOutline();   // (the edge stays: Home only centres it there, since 3.06)
        if (_split != null) _tbHalf = _toolbarSide == _split.Left ? 1 : _toolbarSide == _split.Right ? 2 : 0;
        ToolbarShift.BeginAnimation(TranslateTransform.XProperty, null);
        ToolbarShift.BeginAnimation(TranslateTransform.YProperty, null);
        ToolbarShift.X = ToolbarShift.Y = 0;
        ApplyToolbarPlace();
        ViewerHost.UpdateLayout();
        SaveToolbarPlace();
        UpdateToolbarSide();
        SyncWideLength(TimeSpan.FromMilliseconds(120));
        _lookUp?.Reposition();   // (anchored to another edge, it sets the page's room up again for it)
        if (_lookUp?.IsDocked != true) GlideToolbarFrom(before, false);
    }

    /// <summary>A glide from where the tool bar was (<paramref name="before"/>) to where it is now; turned, its buttons
    /// also fade back in.</summary>
    private void GlideToolbarFrom(Rect? before, bool turned)
    {
        if (before is not Rect b || ToolbarOutline() is not Rect a) return;
        var from = new Vector(b.X + b.Width / 2 - (a.X + a.Width / 2), b.Y + b.Height / 2 - (a.Y + a.Height / 2));
        var time = TimeSpan.FromMilliseconds(280);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (from.Length >= 0.5)
        {
            ToolbarShift.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(ToolbarShift.X + from.X, ToolbarShift.X, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            ToolbarShift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(ToolbarShift.Y + from.Y, ToolbarShift.Y, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }
        if (turned) ToolbarButtons.BeginAnimation(OpacityProperty, new DoubleAnimation(0.15, 1, time) { EasingFunction = ease });
    }

    private void SaveToolbarPlace()
    {
        _s.ToolbarEdge = _tbEdge.ToString().ToLowerInvariant();
        _s.ToolbarHalf = _tbHalf;
        _s.ToolbarX = (double)ToolbarShift.GetAnimationBaseValue(TranslateTransform.XProperty);
        _s.ToolbarY = (double)ToolbarShift.GetAnimationBaseValue(TranslateTransform.YProperty);
        _s.Save();
    }

    /// <summary>At launch: the edge the tool bar was docked to (and its half), and whether it has the annotation tools.</summary>
    private void RestoreToolbarPlace()
    {
        _tbEdge = _s.ToolbarEdge switch
        {
            "top" => ToolbarEdge.Top, "left" => ToolbarEdge.Left, "right" => ToolbarEdge.Right, _ => ToolbarEdge.Bottom,
        };
        _tbHalf = Math.Clamp(_s.ToolbarHalf, 0, 2);
        ApplyToolbarPlace();
        ApplyToolbarTools();
        ApplyLookUpEnabled();
    }

    /// <summary>At launch, once the pairs are back (with "Open where I left off"): the half of the split view the tool bar
    /// was docked in, and its spot there.</summary>
    private void RestoreToolbarHalf()
    {
        if (_split == null || _s.ToolbarHalf is not (1 or 2)) return;
        _tbHalf = _s.ToolbarHalf;
        ApplyToolbarPlace();
        ViewerHost.UpdateLayout();
        SetToolbarOffset(_s.ToolbarX, _s.ToolbarY);
    }

    /// <summary>Split view: a press on one of the tool bar's buttons or its page box first makes the half the tool bar works
    /// on the active side, so the side panel and the keys follow what the tool bar does (the page box keeps the keyboard).
    /// A press on the tool bar's background, to drag it, doesn't.</summary>
    private void ActivateToolbarSide(MouseButtonEventArgs e)
    {
        if (_split == null || _home || ToolbarTab is not { } side || side == _active || e.OriginalSource is not DependencyObject src) return;
        bool control = false;
        for (DependencyObject? d = src; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is ButtonBase or TextBoxBase) control = true;
            if (ReferenceEquals(d, Toolbar)) { if (control) Activate(side, focus: false); return; }
        }
    }

    /// <summary>Split view came, went or changed: the layer's columns follow the halves. Docked in a half, the tool bar
    /// keeps its spot on its edge, which becomes the edge of the whole reading area when the split closes (at the bottom
    /// in the middle of a half, it ends up at the bottom in the middle). Then it works on the half it's over.</summary>
    private void ToolbarFollowsSplit()
    {
        ToolbarGapCol.Width = SplitGapCol.Width;
        ToolbarRightCol.Width = RightPaneCol.Width;
        if (_split == null) _tbHalf = 0;
        if ((_split != null ? _tbHalf : 0) != _tbHalfApplied) ApplyToolbarPlace();
        ViewerHost.UpdateLayout();
        SetToolbarOffset((double)ToolbarShift.GetAnimationBaseValue(TranslateTransform.XProperty),
                         (double)ToolbarShift.GetAnimationBaseValue(TranslateTransform.YProperty));   // (inside, and on the half it's over)
    }

    /// <summary>Split view: the half the tool bar mostly sits over (more than half of it) gets its buttons; across the
    /// line, the active side does.</summary>
    private void UpdateToolbarSide()
    {
        DocumentTab? side = null;
        if (_split != null && ToolbarOutline() is Rect t && t.Width * t.Height > 0)
        {
            static double Area(Rect r) => r.IsEmpty ? 0 : r.Width * r.Height;
            double all = Area(t);
            if (Area(Rect.Intersect(t, HalfRect(1))) > all / 2) side = _split.Left;
            else if (Area(Rect.Intersect(t, HalfRect(2))) > all / 2) side = _split.Right;
        }
        if (side == _toolbarSide) return;
        _toolbarSide = side;
        UpdateZoomLabel();
        ShowPageNumber(ToolbarTab);
        UpdateBookmarkState();
    }

    // ---------------------------------------------------------------- folding, length, tools

    /// <summary>On the home page the tool bar folds to its first two buttons, evenly towards its middle, and unfolds again
    /// when a document is back on screen.</summary>
    private void UpdateToolbarCompact()
    {
        bool compact = _home || _active == null;
        if (compact == _toolbarCompact) return;
        if (_lookUp?.IsOpen == true) _lookUp.CloseNow();
        _toolbarCompact = compact;
        bool animate = IsLoaded && SystemParameters.ClientAreaAnimation;
        var time = TimeSpan.FromMilliseconds(animate ? 300 : 0);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        bool up = ToolbarUpright;
        var size = ToolbarLength;
        double from = up ? ToolbarRest.ActualHeight : ToolbarRest.ActualWidth;
        ToolbarRest.IsHitTestVisible = !compact;
        if (compact)
        {
            ToolbarRest.BeginAnimation(size, new DoubleAnimation(from, 0, time) { EasingFunction = ease });
            ToolbarRest.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(time.TotalMilliseconds * 0.6)));
            if (ToolbarRest.IsKeyboardFocusWithin) _active?.Viewer.FocusView();
            return;
        }
        // unfold to the length its buttons need now
        ToolbarRest.BeginAnimation(size, null);
        ToolbarRest.SetValue(size, double.NaN);
        ToolbarRest.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var grow = new DoubleAnimation(from, Along(ToolbarRest.DesiredSize, up), time) { EasingFunction = ease };
        grow.Completed += (_, _) =>
        {
            if (_toolbarCompact || ToolbarUpright != up) return;
            ToolbarRest.BeginAnimation(size, null);   // back to its natural length (the page box can grow)
            SetToolbarOffset(ToolbarShift.X, ToolbarShift.Y);   // still inside the window at full length
        };
        ToolbarRest.BeginAnimation(size, grow);
        ToolbarRest.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(time.TotalMilliseconds * 0.7))
        {
            BeginTime = TimeSpan.FromMilliseconds(time.TotalMilliseconds * 0.3),
        });
    }

    /// <summary>After turning: folded (or not) along the new direction, at once.</summary>
    private void ResetFold()
    {
        foreach (var p in new[] { WidthProperty, HeightProperty })
        {
            ToolbarRest.BeginAnimation(p, null);
            ToolbarRest.SetValue(p, double.NaN);
            Toolbar.BeginAnimation(p, null);
        }
        ToolbarRest.BeginAnimation(OpacityProperty, null);
        ToolbarRest.Opacity = _toolbarCompact ? 0 : 1;
        if (_toolbarCompact) ToolbarRest.SetValue(ToolbarLength, 0.0);
        _toolbarWide = false;
    }

    /// <summary>The tool bar's length with all its buttons showing.</summary>
    private double ToolbarFullLength()
    {
        bool up = ToolbarUpright;
        double l = 0;
        foreach (UIElement c in ToolbarButtons.Children)
            if (c != ToolbarRest) l += Along(c.DesiredSize, up);   // Home, Full screen, the eyes
        foreach (UIElement c in ToolbarRest.Children) l += Along(c.DesiredSize, up);
        return l + 2 * (Toolbar.BorderThickness.Left + Toolbar.Padding.Left);
    }

    // ---------------------------------------------------------------- the eyes: Look up

    private bool _blinking;

    /// <summary>The eyes on the Look up button blink once, exactly as in the opening animation: shut to 8% in 0.09 s, open
    /// again in 0.14 s, about their eye line. Pointing at them, clicking them and opening Look up (from its shortcut or
    /// a menu too) all blink them; a blink already under way runs its course.</summary>
    private void BlinkEyes()
    {
        if (_blinking || !SystemParameters.ClientAreaAnimation) return;
        _blinking = true;
        var b = new DoubleAnimationUsingKeyFrames();
        b.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        b.KeyFrames.Add(new EasingDoubleKeyFrame(0.08, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.09)), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        b.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.23)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        b.Completed += (_, _) => _blinking = false;
        LookUpEyesBlink.BeginAnimation(ScaleTransform.ScaleYProperty, b);
    }

    private void LookUpButton_MouseEnter(object sender, MouseEventArgs e) => BlinkEyes();

    /// <summary>The eyes open Look up as its shortcut does (with the selected text, if any), or close it when it's open.</summary>
    private void LookUpButton_Click(object sender, RoutedEventArgs e)
    {
        BlinkEyes();
        if (_lookUp?.IsOpen == true) _lookUp.Close();
        else LookUp();
    }

    /// <summary>The tool bar's length while Look up is open in it: at least long enough for a useful page (the home
    /// page's folded tool bar, or one without the annotation tools, grows that far), and inside the part of the window it
    /// works on (its half, in split view).</summary>
    private double ToolbarLookLength()
    {
        bool up = ToolbarUpright;
        double full = ToolbarFullLength();
        if (full < 120) full = up ? 620 : 720;   // not measured yet
        double want = Math.Max(full, up ? 520 : 560);
        var area = ToolbarArea();
        double room = (up ? area.Height : area.Width) - 24;
        return Math.Min(want, Math.Max(200, room));
    }

    /// <summary>With Look up open, the tool bar's length follows the length the page is given (it changes with the half
    /// the tool bar works on, and with the window's size), so the two stay the same length.</summary>
    private void SyncWideLength(TimeSpan time)
    {
        if (!_toolbarWide) return;
        double want = ToolbarWideLength();
        if (Math.Abs(want - _wideTarget) <= 0.5) return;
        _wideTarget = want;
        Toolbar.BeginAnimation(ToolbarLength, new DoubleAnimation(want, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>Look up opening in (or leaving) a short tool bar: it grows to a useful length, evenly from its middle
    /// (its buttons stay in the middle), and shrinks back as Look up closes. Lengths come from the buttons, never from the
    /// tool bar's own size, which can still hold a room from before it turned.</summary>
    private void WidenToolbar(bool on, TimeSpan time)
    {
        var size = ToolbarLength;
        var ease = new CubicEase { EasingMode = on ? EasingMode.EaseOut : EasingMode.EaseInOut };
        double natural = ToolbarNaturalLength();
        // where it is now: mid-way through growing or shrinking, or at the length of its buttons
        double now = _toolbarWide && Toolbar.GetValue(size) is double v && !double.IsNaN(v) ? v : natural;
        if (on)
        {
            double want = ToolbarWideLength();
            if (want <= natural + 0.5) return;   // long enough already
            _toolbarWide = true;
            _wideTarget = want;
            Toolbar.BeginAnimation(size, new DoubleAnimation(now, want, time) { EasingFunction = ease });
            return;
        }
        if (!_toolbarWide) return;
        _toolbarWide = false;
        if (time <= TimeSpan.Zero || natural <= 2 * ToolbarInset + 1) { Toolbar.BeginAnimation(size, null); return; }
        var shrink = new DoubleAnimation(now, natural, time) { EasingFunction = ease };
        shrink.Completed += (_, _) => { if (!_toolbarWide) Toolbar.BeginAnimation(size, null); };   // back to fitting its buttons
        Toolbar.BeginAnimation(size, shrink);
    }

    /// <summary>Settings → "Annotation tools in tool bar": off, the tool bar is shorter (the tools stay in the
    /// right-click menu and on their shortcuts).</summary>
    private void ApplyToolbarTools()
    {
        var v = _s.ToolbarTools ? Visibility.Visible : Visibility.Collapsed;
        ToolGroup.Visibility = ToolGroupSep.Visibility = v;
        if (!_toolbarCompact)
        {
            ToolbarRest.BeginAnimation(ToolbarLength, null);
            ToolbarRest.SetValue(ToolbarLength, double.NaN);
        }
        Dispatcher.InvokeAsync(() => SetToolbarOffset(ToolbarShift.X, ToolbarShift.Y), DispatcherPriority.Loaded);   // inside at its new length
    }

    /// <summary>Settings → Performance optimization → "Look up" off: the eyes leave the tool bar.</summary>
    private void ApplyLookUpEnabled()
    {
        var v = _s.Perf.LookUp ? Visibility.Visible : Visibility.Collapsed;
        if (LookUpButton.Visibility == v) return;
        LookUpButton.Visibility = v;
        if (!_toolbarCompact)
        {
            ToolbarRest.BeginAnimation(ToolbarLength, null);
            ToolbarRest.SetValue(ToolbarLength, double.NaN);
        }
        Dispatcher.InvokeAsync(() => SetToolbarOffset(ToolbarShift.X, ToolbarShift.Y), DispatcherPriority.Loaded);
    }

    private void SettingsTools_Click(object sender, RoutedEventArgs e)
    {
        _s.ToolbarTools = SettingsToolsSwitch.IsChecked == true;
        _s.Save();
        ApplyToolbarTools();
    }
}
