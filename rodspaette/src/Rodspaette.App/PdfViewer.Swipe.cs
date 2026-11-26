using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Rodspaette.App;

// Two-finger swipe back and forward (4.03; forward since 4.04), as in a browser. A sideways swipe on the touchpad that
// would take the view further left than it can go (straight away when the page fits the window; on a zoomed-in page, only
// once the page can't move further that way) pulls a round arrow in from the left edge; further right than it can go, an
// arrow from the right edge. Past the mark the arrow fills with colour, and letting go goes back (or forward), as Alt+←
// and Alt+→ do; swiping the other way first puts the arrow away. A swipe that began by moving a zoomed-in page sideways
// never goes back or forward, not even when the page runs into its edge: the next swipe does. A swipe that is mostly up
// or down is scrolling, and doesn't either.
public sealed partial class PdfViewer
{
    private const double SwipeStart = 40, SwipeMark = 450;   // wheel units (a notch is 120): where the arrow shows, where it's armed
    private const int SwipeGapMs = 180;                       // no wheel message for this long: the fingers have let go
    private const double ArrowSize = 46;
    private DateTime _wheelAt;                                // the last wheel message, either way
    private double _swipeAcross, _swipeDown;                  // how far this gesture has gone sideways, and up or down
    private bool _swipeMoved;                                 // this gesture moved the page sideways: it can't go anywhere
    private int _swipeDir;                                    // -1: back (the arrow comes from the left), +1: forward
    private double _swipePull;                                // how far past the edge it has pulled
    private bool _swipeArmed;
    private DispatcherTimer? _swipeLetGo;
    private Border? _swipeArrow;
    private IconView? _swipeIcon;

    /// <summary>For the window's WM_MOUSEHWHEEL handler (two-finger sideways swipe, tilt wheel); positive = right.</summary>
    public void HorizontalWheel(int delta)
    {
        NextWheel();
        _swipeAcross += Math.Abs(delta);
        if (_swipePull > 0)
        {
            _swipePull = Math.Max(0, _swipePull + _swipeDir * delta);   // on towards the mark, or back out
            RestartLetGo();
            ShowSwipe();
            return;
        }
        if (delta == 0) return;
        int dir = delta < 0 ? -1 : 1;
        bool fits = _sv.ScrollableWidth <= 0.5;
        bool atEdge = fits || (dir < 0 ? _sv.HorizontalOffset <= 0.5 : _sv.HorizontalOffset >= _sv.ScrollableWidth - 0.5);
        if (atEdge)
        {
            bool can = dir < 0 ? CanGoBack : CanGoForward;
            if (can && !_swipeMoved && _swipeDown <= _swipeAcross * 0.5 && _editor == null && IsVisible)
            {
                _swipeDir = dir;
                _swipePull = Math.Abs(delta);
                RestartLetGo();
                ShowSwipe();
            }
            return;
        }
        _swipeMoved = true;
        ScrollHorizontal(delta * WheelStep(_sv.ViewportHeight) * _settings.ScrollSpeed);
    }

    /// <summary>The wheel moved up or down (the page scrolls): a gesture that is mostly that goes nowhere.</summary>
    private void SwipeSawVertical(int delta)
    {
        NextWheel();
        _swipeDown += Math.Abs(delta);
        if (_swipePull > 0 && _swipeDown > _swipeAcross * 0.5) EndSwipe(false);
    }

    /// <summary>After a pause in the wheel messages, the next one starts a new gesture.</summary>
    private void NextWheel()
    {
        var now = DateTime.UtcNow;
        if ((now - _wheelAt).TotalMilliseconds > SwipeGapMs)
        {
            if (_swipePull > 0) EndSwipe(_swipePull >= SwipeMark);
            _swipeAcross = _swipeDown = 0;
            _swipeMoved = false;
        }
        _wheelAt = now;
    }

    private void RestartLetGo()
    {
        if (_swipeLetGo == null)
        {
            _swipeLetGo = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SwipeGapMs) };
            _swipeLetGo.Tick += (_, _) => EndSwipe(_swipePull >= SwipeMark);
        }
        _swipeLetGo.Stop();
        _swipeLetGo.Start();
    }

    /// <summary>The fingers let go (or the swipe turned into scrolling): back or forward, when the arrow was past the mark.</summary>
    private void EndSwipe(bool go)
    {
        _swipeLetGo?.Stop();
        int dir = _swipeDir;
        _swipePull = 0;
        _swipeArmed = false;
        HideSwipeArrow(go);
        if (!go || !IsVisible) return;
        if (dir < 0 && CanGoBack) GoBack();
        else if (dir > 0 && CanGoForward) GoForward();
    }

    /// <summary>The view is let go or replaced: no swipe carries on.</summary>
    private void CancelSwipe()
    {
        _swipeLetGo?.Stop();
        _swipePull = 0;
        _swipeArmed = false;
        if (_swipeArrow != null) { _fx.Children.Remove(_swipeArrow); _swipeArrow = null; }
    }

    // ---------------------------------------------------------------- the arrow
    /// <summary>Where the arrow is hidden (just outside the edge it comes from) and where it is once armed.</summary>
    private (double Out, double In) ArrowLefts() => _swipeDir < 0
        ? (-ArrowSize - 6, 20)
        : (ActualWidth + 6, ActualWidth - ScrubberWidth - ArrowSize - 20);

    private void ShowSwipe()
    {
        double p = Math.Clamp((_swipePull - SwipeStart) / (SwipeMark - SwipeStart), 0, 1);
        if (_swipeArrow == null)
        {
            if (p <= 0) return;
            _swipeIcon = new IconView
            {
                Data = _swipeDir < 0 ? "M19 12H5 M11 6l-6 6 6 6" : "M5 12h14 M13 6l6 6-6 6",
                Width = 20, Height = 20, StrokeWidth = 2.2, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            _swipeArrow = new Border
            {
                Width = ArrowSize, Height = ArrowSize, CornerRadius = new CornerRadius(ArrowSize / 2), BorderThickness = new Thickness(1),
                Child = _swipeIcon, IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1),
                Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = 0.2 },
            };
            SetArrowLook(false);
            _fx.Children.Add(_swipeArrow);
        }
        // slides in from its edge, halfway down, as the swipe goes on
        var (outX, inX) = ArrowLefts();
        Canvas.SetLeft(_swipeArrow, outX + p * (inX - outX));
        Canvas.SetTop(_swipeArrow, Math.Max(0, (ActualHeight - ArrowSize) / 2));
        _swipeArrow.Opacity = 0.35 + 0.65 * p;
        bool armed = _swipePull >= SwipeMark;
        if (armed == _swipeArmed) return;
        _swipeArmed = armed;
        SetArrowLook(armed);
        if (!armed) return;
        var pop = new DoubleAnimationUsingKeyFrames();
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.14, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)), new CubicEase { EasingMode = EasingMode.EaseOut }));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220)), new CubicEase { EasingMode = EasingMode.EaseInOut }));
        var s = (ScaleTransform)_swipeArrow.RenderTransform;
        s.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    /// <summary>Glass with a blue arrow while pulling; filled once letting go would go.</summary>
    private void SetArrowLook(bool armed)
    {
        if (_swipeArrow == null || _swipeIcon == null) return;
        if (armed)
        {
            _swipeArrow.SetResourceReference(Border.BackgroundProperty, "B.AccentBtn");
            _swipeArrow.BorderBrush = Brushes.Transparent;
            _swipeIcon.IconBrush = Brushes.White;
        }
        else
        {
            _swipeArrow.SetResourceReference(Border.BackgroundProperty, "B.MenuBg");
            _swipeArrow.SetResourceReference(Border.BorderBrushProperty, "B.Hair");
            _swipeIcon.SetResourceReference(IconView.IconBrushProperty, "B.Accent");
        }
    }

    private void HideSwipeArrow(bool went)
    {
        var a = _swipeArrow;
        if (a == null) return;
        _swipeArrow = null;
        _swipeIcon = null;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(went ? 240 : 160));
        fade.Completed += (_, _) => _fx.Children.Remove(a);
        if (went)
        {
            // it went: the arrow swells a little as it fades
            var grow = new DoubleAnimation(1.3, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            var s = (ScaleTransform)a.RenderTransform;
            s.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            s.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }
        else
        {
            // let go before the mark: it slides back out
            a.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(ArrowLefts().Out, TimeSpan.FromMilliseconds(160))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
        }
        a.BeginAnimation(OpacityProperty, fade);
    }
}
