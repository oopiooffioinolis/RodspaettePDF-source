using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Rodspaette.Core;

namespace Rodspaette.App;

// The reading band (4.02): a calm focus mode. A soft band lies on the line being read; ↑ and ↓ move it a line at a
// time (on to the next page at the end of one), and the mouse resting on a line moves it there. The rest of the page
// is dimmed a little, and the view scrolls so the band stays in the upper half. Turned on in Appearance or with its
// shortcut (Ctrl+R by default); Esc turns it off. It draws two shapes over the pages and reads the text of the page
// it is on, nothing else. Settings → Performance optimization → "Reading band" can take it away.
public sealed partial class PdfViewer
{
    private bool _bandOn;
    private int _bandPage = -1, _bandLine = -1;
    private List<ViewRect>? _bandLines;      // the lines of _bandPage, in reading order
    private Rectangle _bandRect = null!;
    private Point _bandMouse;
    private DateTime _bandKeyAt;
    private int _bandGen;

    /// <summary>The reading band shows (Appearance → Reading band; Ctrl+R; Esc turns it off).</summary>
    public bool ReadingBand
    {
        get => _bandOn;
        set
        {
            bool on = value && _settings.Perf.ReadingBand;
            if (on == _bandOn) return;
            _bandOn = on;
            if (on) StartBand(); else StopBand();
        }
    }

    private void InitBand()
    {
        _bandRect = new Rectangle { RadiusX = 5, RadiusY = 5, StrokeThickness = 1, IsHitTestVisible = false };
        _bandRect.SetResourceReference(Shape.FillProperty, "B.AccentSoft");
        _bandRect.SetResourceReference(Shape.StrokeProperty, "B.Accent");
        PreviewKeyDown += Band_Key;
        Loaded += (_, _) =>
        {
            if (!_settings.ReadingBandOn) { ReadingBand = false; return; }
            if (!_bandOn) ReadingBand = true;
            else if (_bandPage < 0) StartBand();
        };
    }

    private void ApplyBandSetting()
    {
        if (!_settings.Perf.ReadingBand) ReadingBand = false;
        else if (_settings.ReadingBandOn) ReadingBand = true;
    }

    private async void StartBand()
    {
        int gen = ++_bandGen;
        if (_top.Length == 0 || !IsVisible) return;   // (a file not on screen starts its band when it's shown)
        var (page, frac) = Anchor(_sv.ViewportHeight * 0.3);
        double y = frac * _h[page] / _k;   // view units on the page
        for (int tries = 0; ; tries++)     // (pages without text are passed over)
        {
            if (await SetBandPage(page, gen)) break;
            if (gen != _bandGen || tries >= 5 || ++page >= _top.Length) return;
            y = 0;
        }
        int i = _bandLines!.FindIndex(l => l.Bottom >= y);
        _bandLine = i < 0 ? _bandLines.Count - 1 : i;
        RedrawAllOverlays();
    }

    private void StopBand()
    {
        _bandGen++;
        _bandPage = _bandLine = -1;
        _bandLines = null;
        if (_bandRect.Parent is Panel p) p.Children.Remove(_bandRect);
        RedrawAllOverlays();
    }

    /// <summary>Puts the band on <paramref name="page"/> (reading its text). False when it has no lines to read.</summary>
    private async System.Threading.Tasks.Task<bool> SetBandPage(int page, int gen)
    {
        if (page < 0 || page >= _top.Length) return false;
        PageText text;
        try
        {
            if (_live.TryGetValue(page, out var el)) text = await EnsureText(el);
            else
            {
                var doc = Doc;
                text = await PdfWorker.Shared.Run(() => doc.GetPageText(page));
            }
        }
        catch { return false; }   // (the file was let go meanwhile)
        if (gen != _bandGen || !_bandOn) return false;
        var lines = LinesOf(text);
        if (lines.Count == 0) return false;
        _bandPage = page;
        _bandLines = lines;
        return true;
    }

    /// <summary>A page's lines: its characters joined left to right, with raised and lowered bits (indices,
    /// exponents) kept on their line.</summary>
    private static List<ViewRect> LinesOf(PageText t)
    {
        var lines = new List<ViewRect>();
        if (t.Chars.Length == 0) return lines;
        foreach (var r in t.GetRangeRects(0, t.Chars.Length))
        {
            if (r.Height < 2 || r.Width < 1.5) continue;
            if (lines.Count > 0)
            {
                var l = lines[^1];
                double overlap = Math.Min(l.Bottom, r.Bottom) - Math.Max(l.Y, r.Y);
                double reach = 3 * Math.Max(l.Height, r.Height);
                if (overlap > Math.Min(l.Height, r.Height) * 0.45 && r.X < l.Right + reach && r.Right > l.X - reach)
                {
                    lines[^1] = l.Union(r);
                    continue;
                }
            }
            lines.Add(r);
        }
        return lines;
    }

    /// <summary>The band's line, as wide as the column it is in.</summary>
    private ViewRect BandRect()
    {
        var lines = _bandLines!;
        var l = lines[_bandLine];
        double left = l.X, right = l.Right;
        foreach (var o in lines)
        {
            double ov = Math.Min(o.Right, l.Right) - Math.Max(o.X, l.X);
            if (ov > Math.Min(o.Width, l.Width) * 0.5) { left = Math.Min(left, o.X); right = Math.Max(right, o.Right); }
        }
        double pad = Math.Max(1.5, l.Height * 0.28);
        return ViewRect.FromLTRB(left - 5, l.Y - pad, right + 5, l.Bottom + pad);
    }

    /// <summary>Called at the end of each page's overlay drawing: the band on its page, a veil over the rest.</summary>
    private void DrawBand(PageElement el)
    {
        if (!_bandOn || _bandRect == null || _bandPage < 0 || _bandLines == null) return;
        var veilBrush = (Brush)FindResource("B.Viewer");
        var page = new Rect(0, 0, _w[el.Index], _h[el.Index]);
        bool here = el.Index == _bandPage && _bandLines != null && _bandLine >= 0 && _bandLine < _bandLines.Count;
        if (!here)
        {
            var veil = new Rectangle { Width = page.Width, Height = page.Height, Fill = veilBrush, Opacity = 0.5, IsHitTestVisible = false };
            el.Overlay.Children.Add(veil);
            return;
        }
        var b = BandRect();
        var band = new Rect(b.X * _k, b.Y * _k, b.Width * _k, b.Height * _k);
        var geo = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(page), new RectangleGeometry(band, 5, 5));
        el.Overlay.Children.Add(new Path { Data = geo, Fill = veilBrush, Opacity = 0.5, IsHitTestVisible = false });
        if (_bandRect.Parent is Panel p && p != el.Overlay) p.Children.Remove(_bandRect);
        if (_bandRect.Parent == null) el.Overlay.Children.Add(_bandRect);
        bool fresh = double.IsNaN(Canvas.GetLeft(_bandRect)) || !ReferenceEquals(_bandRect.Tag, el);
        _bandRect.Tag = el;
        if (fresh)
        {
            _bandRect.BeginAnimation(Canvas.TopProperty, null);
            _bandRect.BeginAnimation(HeightProperty, null);
            Canvas.SetLeft(_bandRect, band.X); Canvas.SetTop(_bandRect, band.Y);
            _bandRect.Width = band.Width; _bandRect.Height = band.Height;
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var d = TimeSpan.FromMilliseconds(120);
        Canvas.SetLeft(_bandRect, band.X);
        _bandRect.Width = band.Width;
        _bandRect.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(band.Y, d) { EasingFunction = ease });
        _bandRect.BeginAnimation(HeightProperty, new DoubleAnimation(band.Height, d) { EasingFunction = ease });
    }

    private void RedrawBandPages(int oldPage)
    {
        if (oldPage >= 0 && _live.TryGetValue(oldPage, out var a)) RedrawOverlay(a);
        if (_bandPage != oldPage && _live.TryGetValue(_bandPage, out var b)) RedrawOverlay(b);
    }

    // ---------------------------------------------------------------- moving it
    private void Band_Key(object sender, KeyEventArgs e)
    {
        if (!_bandOn || _editor != null || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.OriginalSource is TextBox) return;
        if (e.Key == Key.Down) { e.Handled = true; MoveBand(1); }
        else if (e.Key == Key.Up) { e.Handled = true; MoveBand(-1); }
    }

    private async void MoveBand(int step)
    {
        if (_bandLines == null || _bandPage < 0) { StartBand(); return; }
        _bandKeyAt = DateTime.UtcNow;
        int old = _bandPage;
        int next = _bandLine + step;
        if (next >= 0 && next < _bandLines.Count) _bandLine = next;
        else
        {
            int gen = _bandGen;
            int p = _bandPage;
            for (int tries = 0; tries < 6; tries++)   // (pages without text are passed over)
            {
                p += step;
                if (p < 0 || p >= _top.Length) return;
                if (await SetBandPage(p, gen)) break;
                if (gen != _bandGen) return;
            }
            if (_bandPage != p) return;
            _bandLine = step > 0 ? 0 : _bandLines!.Count - 1;
        }
        KeepBandInView();
        RedrawBandPages(old);
    }

    /// <summary>The view scrolls when the band would leave its upper part.</summary>
    private void KeepBandInView()
    {
        if (_bandLines == null || _bandPage < 0) return;
        var b = BandRect();
        double y = _top[_bandPage] + b.Y * _k;
        double vt = _sv.VerticalOffset, vh = _sv.ViewportHeight;
        if (y < vt + vh * 0.12 || y + b.Height * _k > vt + vh * 0.72)
            _sv.ScrollToVerticalOffset(Math.Clamp(y - vh * 0.32, 0, _sv.ScrollableHeight));
    }

    /// <summary>The mouse resting on a line takes the band there (not right after a key moved it).</summary>
    private void BandFollowMouse(PageElement el, ViewPoint p, Point at)
    {
        if (!_bandOn || (DateTime.UtcNow - _bandKeyAt).TotalMilliseconds < 900) return;
        if ((at - _bandMouse).Length < 6) return;
        _bandMouse = at;
        if (el.Text == null) return;
        var lines = el.Index == _bandPage && _bandLines != null ? _bandLines : LinesOf(el.Text);
        int i = lines.FindIndex(l => p.Y >= l.Y - 1 && p.Y <= l.Bottom + 1 && p.X >= l.X - 4 && p.X <= l.Right + 4);
        if (i < 0 || (el.Index == _bandPage && i == _bandLine)) return;
        int old = _bandPage;
        _bandPage = el.Index;
        _bandLines = lines;
        _bandLine = i;
        RedrawBandPages(old);
    }
}
