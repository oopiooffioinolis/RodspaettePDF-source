using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Rodspaette.Core;

namespace Rodspaette.App;

// Reference peeks (4.02). Most papers and many books link their "Fig. 2.1", "Eq. (3.4)" and "[12]" to the place they
// mean. Pointing at such a link shows that place in a small card, drawn at about the size the page is shown at; a click
// (Select tool) goes there. Web links open in the normal browser. The peeks can be turned off in Settings → Performance
// optimization.
// Back and forward (4.02, forward and no pill since 4.04), as in a browser. Each jump — a link (however near: since
// 4.06), the contents, a bookmark, the markup list, the page box, the scrubber, a search result a screen or more away —
// remembers where the reading was; Alt+← (or a two-finger swipe, PdfViewer.Swipe.cs) goes back there, and Alt+→
// forward again to where back was pressed. A new jump forgets what was ahead. A run of search results goes back to
// where the search started.
public sealed partial class PdfViewer
{
    private LinkInfo? _linkDown;           // the link the left button went down on
    private Point _linkDownAt;
    private LinkInfo? _hoverLink;          // the link the mouse is over
    private PageElement? _hoverLinkEl;
    private DispatcherTimer _peekTimer = null!;
    private Border? _peekCard;
    private int _peekGen;

    private readonly List<(int Page, double Frac, bool Search)> _back = new();   // where to go back to (the latest last)
    private readonly List<(int Page, double Frac)> _forward = new();             // where back was pressed (the latest last)

    private void InitLinks()
    {
        _peekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _peekTimer.Tick += (_, _) =>
        {
            _peekTimer.Stop();
            if (_hoverLink is { } l && _hoverLinkEl is { Live: true } el && el.IsMouseOver) ShowPeek(el, l);
        };
    }

    // ================================================================= links
    private static LinkInfo? LinkAt(PageElement el, ViewPoint p) =>
        el.Links?.FirstOrDefault(l => l.Box.Inflate(1).Contains(p.X, p.Y));

    private async void LoadLinks(PageElement el)
    {
        if (el.Links != null || el.LinksLoading) return;
        el.LinksLoading = true;
        var doc = Doc;
        int i = el.Index;
        try
        {
            var links = await PdfWorker.Shared.Run(() => doc.GetLinks(i), background: true);
            if (el.Live) el.Links = links;
        }
        catch { /* document closed or replaced meanwhile */ }
        finally { el.LinksLoading = false; }
    }

    /// <summary>The mouse moved over a page (no button down): a hand over links (Select tool), and a peek after a moment.</summary>
    private void UpdateLink(PageElement el, ViewPoint p)
    {
        if (el.Links == null) { LoadLinks(el); return; }
        var link = _editor == null ? LinkAt(el, p) : null;
        if (link != null && _tool == Tool.Select && el.Cursor == null) el.Cursor = Cursors.Hand;
        if (ReferenceEquals(link, _hoverLink)) return;
        HidePeek();
        _hoverLink = link;
        _hoverLinkEl = link != null ? el : null;
        if (link is { TargetPage: >= 0 } && _settings.Perf.Peek) _peekTimer.Start();
    }

    private void LinkLeave(PageElement el)
    {
        if (_hoverLinkEl != el) return;
        _hoverLink = null;
        _hoverLinkEl = null;
        HidePeek();
    }

    private async void FollowLink(LinkInfo link, int source)
    {
        HidePeek();
        if (link.TargetPage >= 0 && link.TargetPage < _top.Length)
        {
            var doc = Doc;
            int target = link.TargetPage;
            double? y = null;
            try
            {
                var peek = await PdfWorker.Shared.Run(() => Peek(doc, source, link));
                y = peek.Y;
                // a figure's link that points at its caption, under the picture: to the top of the picture instead
                if (peek.Figure && (y == null || peek.Area.Y + 8 < y)) y = peek.Area.Y + 8;
            }
            catch { }
            GoToPage(target, y);
            FocusView();
        }
        else if (link.Uri is { } u && Uri.TryCreate(u, UriKind.Absolute, out var uri)
                 && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto))
        {
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
        }
    }

    /// <summary>Where a link goes, and what to show of it. A link that names only a page goes where its own words
    /// say ("Fig. 3", "Eq. (12)", "[12]"), when that page has their match. (PDF engine thread.)</summary>
    private static (ViewRect Area, bool Figure, double? Y) Peek(PdfDocument doc, int source, LinkInfo link)
    {
        string? label = link.PdfY == null && source >= 0 && source < doc.PageCount ? doc.LinkLabel(source, link.Box) : null;
        return doc.PeekRegion(link.TargetPage, link.PdfX, link.PdfY, label);
    }

    // ================================================================= the peek card
    /// <summary>The place a link goes to, in a card beside the link: the text column there, and for a figure the whole
    /// picture with its caption, even when the link points at the caption under it (PeekLayout). The card is as wide as
    /// the view allows and up to about two thirds of it tall, showing the page at the size pages are shown at (or
    /// smaller, to fit); it goes under the link, or over it when there's more room there.</summary>
    private async void ShowPeek(PageElement el, LinkInfo link)
    {
        HidePeek();
        int gen = ++_peekGen;
        int target = link.TargetPage;
        if (target < 0 || target >= _top.Length) return;
        var doc = Doc;
        int source = el.Index;
        ViewRect area;
        try { area = (await PdfWorker.Shared.Run(() => Peek(doc, source, link), background: true)).Area; }
        catch { return; }
        if (gen != _peekGen || !el.Live || !IsVisible || area.Width < 1 || area.Height < 1) return;

        const double Margin = 12, Chrome = 10, MaxH = 520;   // (Chrome: the card's border and padding, both sides)
        var a = el.TranslatePoint(new Point(link.Box.X * _k, link.Box.Y * _k), this);
        var b = el.TranslatePoint(new Point(link.Box.Right * _k, link.Box.Bottom * _k), this);
        double maxW = Math.Max(120, ActualWidth - ScrubberWidth - 2 * Margin - Chrome);
        double roomBelow = ActualHeight - Margin - (b.Y + 8) - Chrome, roomAbove = a.Y - 8 - Margin - Chrome;
        double kWant = Math.Min(maxW / area.Width, Math.Max(_k, 1.0));   // DIPs per point in the card
        bool below = area.Height * kWant <= Math.Min(MaxH, roomBelow) || roomBelow >= roomAbove;
        double room = Math.Max(60, Math.Min(MaxH, below ? roomBelow : roomAbove));
        double k = Math.Max(0.3, Math.Min(kWant, room / area.Height));
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double scale = k * dpi;
        int rx = (int)Math.Floor(area.X * scale), ry = (int)Math.Floor(area.Y * scale);
        int rw = Math.Max(1, (int)Math.Ceiling(area.Width * scale)), rh = Math.Max(1, (int)Math.Ceiling(area.Height * scale));
        if ((long)rw * rh > 8_000_000) return;

        // the card: the page's paper until the picture comes, and where it is in the file
        var img = new Image { Width = rw / dpi, Height = rh / dpi, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var label = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 2, 7, 3), Margin = new Thickness(0, 0, 6, 6),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new TextBlock { Text = "p. " + _tab.LabelOf(target), FontSize = 11.5 },
        };
        label.SetResourceReference(Border.BackgroundProperty, "B.MenuBg");
        ((TextBlock)label.Child).SetResourceReference(TextBlock.ForegroundProperty, "B.Muted");
        var paper = new Grid { Background = new SolidColorBrush(Theme.PaperColor(Theme.Current, Theme.TintPages)) };
        paper.Children.Add(img);
        paper.Children.Add(label);
        paper.Clip = new RectangleGeometry(new Rect(0, 0, img.Width, img.Height), 6, 6);
        var card = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(4), Child = paper,
            Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Direction = 270, Opacity = 0.2 },
            Opacity = 0, RenderTransform = new ScaleTransform(0.94, 0.94),
        };
        card.SetResourceReference(Border.BackgroundProperty, "B.MenuBg");
        card.SetResourceReference(Border.BorderBrushProperty, "B.Hair");

        // over the middle of the page the link is on, kept inside the view
        double cw = img.Width + Chrome, ch = img.Height + Chrome;
        double pageMid = el.TranslatePoint(new Point(_w[el.Index] / 2, 0), this).X;
        double left = Math.Clamp(pageMid - cw / 2, Margin, Math.Max(Margin, ActualWidth - ScrubberWidth - Margin - cw));
        double top = Math.Clamp(below ? b.Y + 8 : a.Y - 8 - ch, Margin, Math.Max(Margin, ActualHeight - Margin - ch));
        Canvas.SetLeft(card, left);
        Canvas.SetTop(card, top);
        card.RenderTransformOrigin = new Point(Math.Clamp((a.X - left) / cw, 0, 1), below ? 0 : 1);
        _fx.Children.Add(card);
        _peekCard = card;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
        var grow = new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, grow);

        var theme = Theme.Current;
        bool tint = Theme.TintPages;
        try
        {
            var px = await PdfWorker.Shared.Run(() =>
            {
                if (gen != _peekGen) return null;
                var bgra = doc.Render(target, scale, rx, ry, rw, rh);
                Theme.TintPixels(bgra, theme, tint);
                return bgra;
            }, background: true);
            if (px == null || gen != _peekGen) return;
            img.Source = MakeBitmap(px, rw, rh);
        }
        catch { }
    }

    private void HidePeek()
    {
        _peekTimer?.Stop();
        _peekGen++;
        if (_peekCard != null) { _fx.Children.Remove(_peekCard); _peekCard = null; }
    }

    // ================================================================= back and forward
    /// <summary>A jump is about to happen: where the view is now is where back returns to, and what was ahead is
    /// forgotten (as in a browser). A run of search results keeps the place the search started from.</summary>
    private bool PushBack(bool search)   // (true: a place was added)
    {
        if (_top.Length == 0) return false;
        _forward.Clear();
        var (page, frac) = Anchor(0);
        if (search && _back.Count > 0 && _back[^1].Search) return false;
        if (_back.Count > 0 && _back[^1].Page == page && Math.Abs(_back[^1].Frac - frac) < 0.05) return false;
        _back.Add((page, frac, search));
        if (_back.Count > 30) _back.RemoveAt(0);
        return true;
    }

    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;

    /// <summary>Back to where the reading was before the last jump (Alt+←, or a two-finger swipe).</summary>
    public void GoBack()
    {
        if (_back.Count == 0 || _top.Length == 0) return;
        var (page, frac, _) = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        var (hp, hf) = Anchor(0);
        _forward.Add((hp, hf));
        if (_forward.Count > 30) _forward.RemoveAt(0);
        Travel(page, frac);
    }

    /// <summary>Forward again, to where back was pressed (Alt+→, or a two-finger swipe the other way).</summary>
    public void GoForward()
    {
        if (_forward.Count == 0 || _top.Length == 0) return;
        var (page, frac) = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        var (hp, hf) = Anchor(0);
        _back.Add((hp, hf, false));
        if (_back.Count > 30) _back.RemoveAt(0);
        Travel(page, frac);
    }

    private void Travel(int page, double frac)
    {
        page = Math.Clamp(page, 0, _top.Length - 1);
        JumpTo(Math.Max(0, _top[page] + frac * _h[page]), page, null, search: false, record: false);
        FocusView();
    }
}
