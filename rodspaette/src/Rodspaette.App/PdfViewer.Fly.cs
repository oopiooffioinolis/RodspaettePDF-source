using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Rodspaette.App;

// Fly-through jumps (4.02). A jump of more than a couple of screens doesn't just cut: the view zooms out, pages glide
// past in the direction of travel, and the view zooms back in where it lands; the line it was sent to pulses once. It
// takes about 0.6 s and costs the PDF engine nothing (the jump itself happens at the start, so the pages it lands on
// are drawn meanwhile; the rest is the graphics card moving pictures). Short jumps stay instant. Settings → Performance
// optimization → "Fly-through jumps" turns it off.
public sealed partial class PdfViewer
{
    private const double FlyZoom = 0.34;           // how small the view gets on the way
    private Canvas? _flyLayer;
    private Rectangle? _pulse;

    /// <summary>Scrolls to <paramref name="offset"/> for a jump: back (Alt+←) remembers where the view was, and far
    /// jumps fly there. Every jump the reader asks for is remembered, however short (a link to the next page, as in a
    /// browser); a search result only when it is a screen or more away, and a run of them once.
    /// <paramref name="viewY"/>: the line the jump was for, which pulses (view units on the page).</summary>
    private void JumpTo(double offset, int page, double? viewY, bool search, bool record = true)
    {
        double from = _sv.VerticalOffset;
        double far = Math.Abs(offset - from);
        if (record && far > (search ? _sv.ViewportHeight * 0.9 : 1)) PushBack(search);
        bool fly = far > _sv.ViewportHeight * 2.5 && _settings.Perf.FlyThrough && IsVisible && ActualHeight > 80 && ActualWidth > 80;
        if (fly) Fly(offset, page);
        else
        {
            EndFly();
            _sv.ScrollToVerticalOffset(offset);
        }
        if (viewY is double y && !search) Dispatcher.InvokeAsync(() => Pulse(page, y, fly ? 560 : 60), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Fly(double offset, int page)
    {
        EndFly();
        bool forward = offset > _sv.VerticalOffset;
        var shot = Snapshot();
        _sv.ScrollToVerticalOffset(offset);   // the landing place starts drawing now
        if (shot == null) return;

        double w = ActualWidth, h = ActualHeight;
        var layer = new Canvas { Width = w, Height = h, ClipToBounds = true, IsHitTestVisible = false };
        var backdrop = new Rectangle { Width = w, Height = h };
        backdrop.SetResourceReference(Shape.FillProperty, "B.Viewer");
        layer.Children.Add(backdrop);

        // the pages on the way: paper (and their pictures, where the scrubber already has them), zoomed out
        int from = CurrentPage;
        double pw = (_w.Length > 0 ? _w[Math.Clamp(page, 0, _w.Length - 1)] : w * 0.7) * FlyZoom;
        double ph = (_h.Length > 0 ? _h[Math.Clamp(page, 0, _h.Length - 1)] : h) * FlyZoom;
        double gap = Gap * FlyZoom * 1.6;
        var column = new Canvas { Width = w, Height = h };
        const int N = 7;
        var paper = new SolidColorBrush(Theme.PaperColor(Theme.Current, Theme.TintPages));
        for (int i = 0; i < N; i++)
        {
            int p = from + (int)Math.Round((page - from) * (i + 1) / (double)(N + 1));
            var card = new Border { Width = pw, Height = ph, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), Background = paper };
            card.SetResourceReference(Border.BorderBrushProperty, "B.PageShadow");
            if (ThumbFor(p) is { } img) card.Child = new Image { Source = img, Stretch = Stretch.Fill };
            Canvas.SetLeft(card, (w - pw) / 2);
            Canvas.SetTop(card, h / 2 - ph / 2 + (forward ? 1 : -1) * (i - (N - 1) / 2.0) * (ph + gap));
            column.Children.Add(card);
        }
        var columnMove = new TranslateTransform();
        column.RenderTransform = columnMove;
        column.Opacity = 0;
        layer.Children.Add(column);

        // the view as it was, shrinking away
        var old = new Image { Source = shot, Width = w, Height = h, RenderTransformOrigin = new Point(0.5, 0.5) };
        var oldScale = new ScaleTransform(1, 1);
        var oldMove = new TranslateTransform();
        old.RenderTransform = new TransformGroup { Children = { oldScale, oldMove } };
        layer.Children.Add(old);

        _flyLayer = layer;
        _fx.Children.Add(layer);

        // the view where it lands: small at first, under the layer, growing back as the layer fades
        var liveScale = new ScaleTransform(FlyZoom, FlyZoom);
        var liveMove = new TranslateTransform(0, (forward ? 1 : -1) * h * 0.18);
        _sv.RenderTransformOrigin = new Point(0.5, 0.5);
        _sv.RenderTransform = new TransformGroup { Children = { liveScale, liveMove } };

        var inOut = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var outE = new CubicEase { EasingMode = EasingMode.EaseOut };
        DoubleAnimation A(double to, int startMs, int durMs, IEasingFunction? e = null, double? fromV = null) =>
            new(to, TimeSpan.FromMilliseconds(durMs)) { From = fromV, BeginTime = TimeSpan.FromMilliseconds(startMs), EasingFunction = e ?? inOut, FillBehavior = FillBehavior.HoldEnd };
        double travel = (forward ? -1 : 1) * h * 0.9;   // pages pass upwards when going forward
        oldScale.BeginAnimation(ScaleTransform.ScaleXProperty, A(FlyZoom, 0, 200));
        oldScale.BeginAnimation(ScaleTransform.ScaleYProperty, A(FlyZoom, 0, 200));
        oldMove.BeginAnimation(TranslateTransform.YProperty, A(travel * 0.5, 120, 260));
        old.BeginAnimation(OpacityProperty, A(0, 150, 120));
        column.BeginAnimation(OpacityProperty, A(1, 110, 90));
        columnMove.BeginAnimation(TranslateTransform.YProperty, A(travel, 110, 380, null, -travel * 0.35));
        var grow = A(1, 380, 240, outE);
        grow.Completed += (_, _) => { if (_flyLayer == layer) EndFly(); };
        liveScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        liveScale.BeginAnimation(ScaleTransform.ScaleYProperty, A(1, 380, 240, outE));
        liveMove.BeginAnimation(TranslateTransform.YProperty, A(0, 380, 240, outE));
        layer.BeginAnimation(OpacityProperty, A(0, 380, 200, outE));
    }

    /// <summary>A fly-through still playing ends now (the view is simply where it landed).</summary>
    private void EndFly()
    {
        if (_flyLayer != null) { _fx.Children.Remove(_flyLayer); _flyLayer = null; }
        if (_sv.RenderTransform is TransformGroup) { _sv.RenderTransform = Transform.Identity; }
    }

    /// <summary>The view as it is now, as a picture (null when it can't be taken).</summary>
    private BitmapSource? Snapshot()
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            int pw = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), ph = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
            if (pw < 2 || ph < 2 || (long)pw * ph > 30_000_000) return null;
            var rtb = new RenderTargetBitmap(pw, ph, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            rtb.Render(_sv);
            rtb.Freeze();
            return rtb;
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- the landing pulse
    /// <summary>The line a jump was for glows once, so the eye finds it.</summary>
    private void Pulse(int page, double viewY, int delayMs)
    {
        EndPulse();
        if (page < 0 || page >= _top.Length) return;
        double lineH = Math.Clamp(16 * _k, 16, 44);
        double left = (_contentWidth - _w[page]) / 2 - _sv.HorizontalOffset + 10;
        double top = _top[page] + viewY * _k - _sv.VerticalOffset - lineH * 0.3;
        var r = new Rectangle
        {
            Width = Math.Max(40, _w[page] - 20), Height = lineH, RadiusX = 5, RadiusY = 5, StrokeThickness = 2,
            Stroke = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0x95, 0x00)), Fill = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0x95, 0x00)),
            Opacity = 0,
        };
        Canvas.SetLeft(r, left);
        Canvas.SetTop(r, top);
        _fx.Children.Add(r);
        _pulse = r;
        var glow = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(delayMs) };
        glow.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160)), new CubicEase { EasingMode = EasingMode.EaseOut }));
        glow.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420))));
        glow.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1000)), new CubicEase { EasingMode = EasingMode.EaseIn }));
        glow.Completed += (_, _) => { if (_pulse == r) EndPulse(); };
        r.BeginAnimation(OpacityProperty, glow);
    }

    private void EndPulse()
    {
        if (_pulse == null) return;
        _fx.Children.Remove(_pulse);
        _pulse = null;
    }
}
