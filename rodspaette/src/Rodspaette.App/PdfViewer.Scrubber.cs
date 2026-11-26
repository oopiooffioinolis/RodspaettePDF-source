using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Rodspaette.Core;

namespace Rodspaette.App;

// The page scrubber (4.02), in place of the scroll bar. A thin strip along the right edge holds the whole file: a thumb
// for where the view is, and marks for the markup (in its colour), the bookmarks (blue) and the search results (orange).
// When the mouse comes close it widens, and the pages around the mouse appear as small pictures, the one under it
// biggest, with what it's called beside it. Click: go to that page (far away, it flies there). Drag: scrub through the
// file. The wheel scrolls as usual. The pictures are small, drawn in the background lane of the PDF engine and kept
// (60 at most); the marks are read once in the background when the file is shown. Settings → Performance optimization →
// "Page scrubber" turns it off (and the scroll bar is back).
public sealed partial class PdfViewer
{
    private const double ThinW = 14, WideW = 66, TrackPad = 6;
    private Grid _scrub = null!;
    private Border _scrubPanel = null!;      // behind it while wide
    private ScrubMarks _scrubMarks = null!;
    private Border _scrubThumb = null!;
    private Canvas _scrubFan = null!;
    private Border _scrubBubble = null!;
    private TextBlock _scrubBubbleText = null!;
    private bool _scrubWide, _scrubDown, _scrubMoved, _scrubPushed, _scrubAdded;
    private List<(int Page, double Frac)>? _scrubForward;
    private double _scrubDownY, _scrubStartOffset, _fanY = -1;
    private DispatcherTimer _scrubCollapse = null!, _marksStart = null!;
    private Dictionary<int, List<(double Y, uint Argb)>>? _markData;
    private int _marksGen;
    private bool _marksComplete;
    private double _marksExtent = -1;
    private readonly Dictionary<int, (ImageSource Img, int Rev)> _thumbs = new();
    private readonly LinkedList<int> _thumbOrder = new();
    private readonly HashSet<int> _thumbPending = new();
    private int _thumbGen;
    private readonly Dictionary<uint, Brush> _markBrushes = new();

    private bool ScrubOn => _settings.Perf.Scrubber;
    /// <summary>How much of the right edge the scroll bar or the scrubber takes.</summary>
    private double ScrubberWidth => ScrubOn ? (_scrub?.ActualWidth ?? ThinW) : Math.Max(0, ActualWidth - _sv.ViewportWidth);
    private double TrackHeight => Math.Max(1, ActualHeight - 2 * TrackPad);

    private void InitScrubber()
    {
        _scrub = new Grid { Width = ThinW, HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent, Cursor = Cursors.Arrow };
        _scrubPanel = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(3, 3, 2, 3), Opacity = 0, IsHitTestVisible = false };
        _scrubPanel.SetResourceReference(Border.BackgroundProperty, "B.Glass");
        _scrubPanel.SetResourceReference(Border.BorderBrushProperty, "B.Hair");
        _scrubThumb = new Border { CornerRadius = new CornerRadius(4), Width = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        _scrubThumb.SetResourceReference(Border.BackgroundProperty, "B.ScrollThumb");
        _scrubMarks = new ScrubMarks { Width = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, TrackPad, 1, TrackPad), IsHitTestVisible = false };
        _scrubFan = new Canvas { IsHitTestVisible = false };
        _scrub.Children.Add(_scrubPanel);
        _scrub.Children.Add(_scrubThumb);
        _scrub.Children.Add(_scrubFan);
        _scrub.Children.Add(_scrubMarks);
        Panel.SetZIndex(_scrub, 6);
        Children.Add(_scrub);

        _scrubBubbleText = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        _scrubBubbleText.SetResourceReference(TextBlock.ForegroundProperty, "B.Card");
        _scrubBubble = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(9, 3, 9, 4), Child = _scrubBubbleText, Visibility = Visibility.Collapsed };
        _scrubBubble.SetResourceReference(Border.BackgroundProperty, "B.Text");
        _fx.Children.Add(_scrubBubble);

        _scrub.MouseLeftButtonDown += Scrub_Down;
        _scrub.MouseMove += Scrub_Move;
        _scrub.MouseLeftButtonUp += Scrub_Up;
        _scrub.LostMouseCapture += (_, _) => { _scrubDown = false; };
        _scrub.PreviewMouseWheel += OnWheel;
        _scrub.MouseLeave += (_, _) => { if (!_scrubDown) HideFan(); };
        PreviewMouseMove += (_, e) => ScrubProximity(e);
        MouseLeave += (_, _) => { if (!_scrubDown && _scrubWide) _scrubCollapse.Start(); };
        SizeChanged += (_, _) => { _marksExtent = -1; UpdateScrubber(); };
        IsVisibleChanged += (_, _) => { if (IsVisible && ScrubOn && _markData == null) _marksStart.Start(); };

        _scrubCollapse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _scrubCollapse.Tick += (_, _) => { _scrubCollapse.Stop(); if (!_scrubDown) Collapse(); };
        _marksStart = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.2) };
        _marksStart.Tick += (_, _) => { _marksStart.Stop(); LoadMarks(); };
        Edited += page => RefreshMarks(page);
        ApplyScrubberSetting();
    }

    private void ApplyScrubberSetting()
    {
        bool on = ScrubOn;
        _scrub.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _sv.VerticalScrollBarVisibility = on ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Visible;
        if (!on) { ResetScrubber(); return; }
        _marksExtent = -1;
        UpdateScrubber();
        if (IsVisible && _markData == null) _marksStart.Start();
    }

    private void ResetScrubber()
    {
        _marksStart?.Stop();
        _marksGen++;
        _markData = null;
        _marksComplete = false;
        _marksExtent = -1;
        _thumbGen++;
        _thumbs.Clear();
        _thumbOrder.Clear();
        _thumbPending.Clear();
        _scrubMarks?.Set(Array.Empty<(double, Brush)>());
        HideFan();
        Collapse();
    }

    // ---------------------------------------------------------------- the strip
    /// <summary>The thumb follows the view; the marks are placed again when the file's length on screen changes.</summary>
    private void UpdateScrubber()
    {
        if (_scrub == null || !ScrubOn || _top.Length == 0) return;
        double extent = Math.Max(1, _canvas.Height);
        double h = TrackHeight;
        double th = Math.Clamp(_sv.ViewportHeight / extent * h, 26, h);
        double y = TrackPad + Math.Clamp(_sv.VerticalOffset / extent * h, 0, h - th);
        _scrubThumb.Height = th;
        _scrubThumb.Margin = new Thickness(0, y, _scrubWide ? 4 : 3, 0);
        if (Math.Abs(_marksExtent - extent) > 0.5) RebuildMarks();
    }

    /// <summary>The marks: markup in its colour, bookmarks blue, search results orange.</summary>
    public void RebuildMarks()
    {
        if (_scrubMarks == null || !ScrubOn || _top.Length == 0) return;
        double extent = Math.Max(1, _canvas.Height);
        _marksExtent = extent;
        var list = new List<(double Frac, Brush Brush)>();
        if (_markData != null)
            foreach (var (page, marks) in _markData)
                if (page < _top.Length)
                    foreach (var (y, argb) in marks) list.Add(((_top[page] + y * _k) / extent, MarkBrush(argb)));
        foreach (var b in _tab.Bookmarks)
            if (b.PageIndex >= 0 && b.PageIndex < _top.Length) list.Add((_top[b.PageIndex] / extent, MarkBrush(0xFF0A84FF)));
        foreach (var hit in _hits)
            if (hit.PageIndex < _top.Length && hit.Rects.Count > 0) list.Add(((_top[hit.PageIndex] + hit.Rects[0].Y * _k) / extent, MarkBrush(0xFFFF9500)));
        _scrubMarks.Set(list);
    }

    private Brush MarkBrush(uint argb)
    {
        if (_markBrushes.TryGetValue(argb, out var b)) return b;
        var c = Color.FromArgb(0xFF, (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return _markBrushes[argb] = brush;
    }

    /// <summary>Reads where the markup is on every page, once, in the background (a page at a time, so the pages on
    /// screen are drawn first).</summary>
    private async void LoadMarks()
    {
        if (!ScrubOn || _markData != null || _top.Length == 0) return;
        int gen = ++_marksGen;
        PdfDocument doc;
        try { doc = Doc; } catch { return; }
        var data = new Dictionary<int, List<(double Y, uint Argb)>>();
        _markData = data;
        _marksComplete = false;
        int n = doc.PageCount;
        for (int p = 0; p < n; p++)
        {
            int page = p;
            List<(double Y, uint Argb)> m;
            try { m = await PdfWorker.Shared.Run(() => doc.GetMarks(page), background: true); }
            catch { return; }
            if (gen != _marksGen) return;
            if (m.Count > 0) data[page] = m;
            if (p % 80 == 79) RebuildMarks();
        }
        _marksComplete = true;
        RebuildMarks();
    }

    private async void RefreshMarks(int page)
    {
        if (_markData == null || page < 0) return;
        int gen = _marksGen;
        var doc = Doc;
        List<(double Y, uint Argb)> m;
        try { m = await PdfWorker.Shared.Run(() => doc.GetMarks(page), background: true); }
        catch { return; }
        if (gen != _marksGen || _markData == null) return;
        if (m.Count > 0) _markData[page] = m; else _markData.Remove(page);
        RebuildMarks();
        _thumbs.Remove(page);
    }

    // ---------------------------------------------------------------- wide, with pages
    private void ScrubProximity(MouseEventArgs e)
    {
        if (!ScrubOn || _scrubDown) return;
        if (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed) return;   // (a selection near the edge)
        double x = e.GetPosition(this).X;
        bool near = x >= ActualWidth - (_scrubWide ? WideW + 26 : ThinW + 12) && x <= ActualWidth + 1;
        if (near)
        {
            _scrubCollapse.Stop();
            if (!_scrubWide) Expand();
        }
        else if (_scrubWide) { HideFan(); _scrubCollapse.Start(); }
    }

    private void Expand()
    {
        if (_scrubWide) return;
        _scrubWide = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _scrub.BeginAnimation(WidthProperty, new DoubleAnimation(WideW, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        _scrubPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
        _scrubThumb.Width = WideW - 16;
        _scrubThumb.SetResourceReference(Border.BackgroundProperty, "B.AccentSoft");
        UpdateScrubber();
    }

    private void Collapse()
    {
        if (_scrub == null || !_scrubWide) return;
        _scrubWide = false;
        HideFan();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _scrub.BeginAnimation(WidthProperty, new DoubleAnimation(ThinW, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        _scrubPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
        _scrubThumb.Width = 8;
        _scrubThumb.SetResourceReference(Border.BackgroundProperty, "B.ScrollThumb");
        UpdateScrubber();
    }

    private int PageAtTrack(double y)
    {
        double frac = Math.Clamp((y - TrackPad) / TrackHeight, 0, 1);
        return Math.Clamp(PageAt(frac * Math.Max(1, _canvas.Height)), 0, Math.Max(0, _top.Length - 1));
    }

    /// <summary>The pages around <paramref name="y"/> (in the strip), the one under it biggest, and its name beside it.</summary>
    private void ShowFan(double y)
    {
        if (_top.Length == 0) return;
        _fanY = y;
        int p = PageAtTrack(y);
        _scrubFan.Children.Clear();
        double cw = WideW - 20;
        var cards = new List<(int Page, double W, double H)>();
        for (int d = -2; d <= 2; d++)
        {
            int j = p + d;
            if (j < 0 || j >= _top.Length) continue;
            double w = cw * (1 - 0.17 * Math.Abs(d));
            cards.Add((j, w, w * _h[j] / Math.Max(1, _w[j])));
        }
        const double gap = 4;
        int mid = cards.FindIndex(c => c.Page == p);
        double total = cards.Sum(c => c.H) + gap * (cards.Count - 1);
        double top = y - cards.Take(mid).Sum(c => c.H + gap) - cards[mid].H / 2;
        top = Math.Clamp(top, TrackPad, Math.Max(TrackPad, TrackPad + TrackHeight - total));
        var paper = new SolidColorBrush(Theme.PaperColor(Theme.Current, Theme.TintPages));
        double midTop = top;
        foreach (var (page, w, h) in cards)
        {
            var card = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(3), Background = paper, BorderThickness = new Thickness(page == p ? 1.5 : 1) };
            card.SetResourceReference(Border.BorderBrushProperty, page == p ? "B.Accent" : "B.PageShadow");
            if (ThumbFor(page) is { } img) card.Child = new Image { Source = img, Stretch = Stretch.Fill };
            if (ThumbFor(page, current: true) == null) RequestThumb(page);   // (none yet, or from before a change of colours)
            Canvas.SetLeft(card, (WideW - 8 - w) / 2);
            Canvas.SetTop(card, top);
            if (page == p) midTop = top;
            _scrubFan.Children.Add(card);
            top += h + gap;
        }
        // what the page is called, to the left
        _scrubBubbleText.Text = "p. " + _tab.LabelOf(p);
        _scrubBubble.Visibility = Visibility.Visible;
        _scrubBubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var at = _scrub.TranslatePoint(new Point(0, midTop + cards[mid].H / 2), this);
        Canvas.SetLeft(_scrubBubble, at.X - _scrubBubble.DesiredSize.Width - 6);
        Canvas.SetTop(_scrubBubble, at.Y - _scrubBubble.DesiredSize.Height / 2);
    }

    private void HideFan()
    {
        _fanY = -1;
        _scrubFan?.Children.Clear();
        if (_scrubBubble != null) _scrubBubble.Visibility = Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- the mouse on the strip
    private void Scrub_Down(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Expand();
        _scrubDown = true;
        _scrubMoved = false;
        _scrubPushed = _scrubAdded = false;
        _scrubForward = null;
        _scrubDownY = e.GetPosition(_scrub).Y;
        _scrubStartOffset = _sv.VerticalOffset;
        _scrub.CaptureMouse();
        Focus();
    }

    private void Scrub_Move(object sender, MouseEventArgs e)
    {
        double y = e.GetPosition(_scrub).Y;
        if (_scrubWide) ShowFan(y);
        if (!_scrubDown) return;
        if (!_scrubMoved && Math.Abs(y - _scrubDownY) > 3)
        {
            _scrubMoved = true;
            if (!_scrubPushed)
            {
                _scrubForward = new(_forward);   // (a short scrub gives it back)
                _scrubAdded = PushBack(false);
                _scrubPushed = true;
            }
        }
        if (!_scrubMoved) return;
        double frac = Math.Clamp((y - TrackPad) / TrackHeight, 0, 1);
        EndFly();
        _sv.ScrollToVerticalOffset(Math.Clamp(frac * Math.Max(1, _canvas.Height) - _sv.ViewportHeight / 2, 0, _sv.ScrollableHeight));
    }

    private void Scrub_Up(object sender, MouseButtonEventArgs e)
    {
        if (!_scrubDown) return;
        e.Handled = true;
        double y = e.GetPosition(_scrub).Y;
        bool moved = _scrubMoved;
        _scrubDown = false;
        _scrub.ReleaseMouseCapture();
        if (!moved) { GoToPage(PageAtTrack(y)); return; }
        // a short scrub: nothing to go back to, and what was ahead is still ahead
        if (_scrubPushed && Math.Abs(_sv.VerticalOffset - _scrubStartOffset) < _sv.ViewportHeight * 0.9)
        {
            if (_scrubAdded && _back.Count > 0) _back.RemoveAt(_back.Count - 1);
            if (_scrubForward != null) { _forward.Clear(); _forward.AddRange(_scrubForward); }
        }
        _scrubForward = null;
        if (!_scrub.IsMouseOver) { HideFan(); _scrubCollapse.Start(); }
    }

    // ---------------------------------------------------------------- page pictures
    /// <summary>A small picture of the page, if one is kept (for the scrubber and the fly-through).</summary>
    private ImageSource? ThumbFor(int page, bool current = false) =>
        _thumbs.TryGetValue(page, out var t) && (!current || t.Rev == Rev(page)) ? t.Img : null;

    private async void RequestThumb(int page)
    {
        if (_thumbPending.Contains(page) || page < 0 || page >= _top.Length) return;
        _thumbPending.Add(page);
        int gen = _thumbGen;
        try
        {
            var doc = Doc;
            var size = doc.GetPageSize(page);
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double scale = (WideW - 20) * dpi * 1.25 / Math.Max(1, size.Width);
            int w = Math.Max(1, (int)Math.Round(size.Width * scale)), h = Math.Max(1, (int)Math.Round(size.Height * scale));
            var theme = Theme.Current;
            bool tint = Theme.TintPages;
            int rev = Rev(page);
            var px = await PdfWorker.Shared.Run(() =>
            {
                if (gen != _thumbGen) return null;
                var b = doc.Render(page, scale, 0, 0, w, h);
                Theme.TintPixels(b, theme, tint);
                return b;
            }, background: true);
            if (px == null || gen != _thumbGen) return;
            _thumbs[page] = (MakeBitmap(px, w, h), rev);
            _thumbOrder.Remove(page);
            _thumbOrder.AddFirst(page);
            while (_thumbOrder.Count > 60) { _thumbs.Remove(_thumbOrder.Last!.Value); _thumbOrder.RemoveLast(); }
            if (_fanY >= 0 && Math.Abs(PageAtTrack(_fanY) - page) <= 2) ShowFan(_fanY);
        }
        catch { }
        finally { if (gen == _thumbGen) _thumbPending.Remove(page); }
    }

    /// <summary>Many small marks, drawn in one go.</summary>
    private sealed class ScrubMarks : FrameworkElement
    {
        private IReadOnlyList<(double Frac, Brush Brush)> _marks = Array.Empty<(double, Brush)>();

        public void Set(IReadOnlyList<(double Frac, Brush Brush)> marks)
        {
            _marks = marks;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double h = ActualHeight, w = ActualWidth;
            foreach (var (f, b) in _marks)
            {
                double y = Math.Clamp(f, 0, 1) * h;
                dc.DrawRoundedRectangle(b, null, new Rect(0, y - 1.5, w, 3), 1, 1);
            }
        }
    }
}
