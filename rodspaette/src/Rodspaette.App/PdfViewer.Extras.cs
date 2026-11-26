using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Threading;
using Rodspaette.Core;

namespace Rodspaette.App;

// 4.02: what the view does beside showing pages, each in its own file: reference peeks with back and forward
// (PdfViewer.Links.cs), the page scrubber (PdfViewer.Scrubber.cs), fly-through jumps (PdfViewer.Fly.cs) and the reading
// band (PdfViewer.Band.cs); since 4.03, the two-finger swipe back and forward (PdfViewer.Swipe.cs). Settings → Performance
// optimization can turn each off, and makes pages lighter to draw.
public sealed partial class PdfViewer
{
    private Canvas _fx = null!;                  // over the pages, never in the mouse's way: peeks, the fly-through, the landing pulse
    private DispatcherTimer _trimTimer = null!;

    /// <summary>The longest side of a page's base picture, in pixels (Settings → Performance optimization → "Pages on screen").</summary>
    private double BaseLimit => _settings.Perf.SharpPages ? 1700.0 : 1100.0;

    private void InitExtras()
    {
        _fx = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        Panel.SetZIndex(_fx, 5);
        Children.Add(_fx);
        _trimTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _trimTimer.Tick += (_, _) => { _trimTimer.Stop(); TrimText(); };
        InitLinks();
        InitScrubber();
        InitBand();
    }

    private void OnScrolledExtras()
    {
        HidePeek();
        EndPulse();
        UpdateScrubber();
    }

    /// <summary>Pages left the screen: in a moment, their text is let go (unless "Text kept after a search" is on).</summary>
    private void ScheduleTrim()
    {
        if (_settings.Perf.KeepPageText) return;
        _trimTimer.Stop();
        _trimTimer.Start();
    }

    /// <summary>Lets go of the text (characters and their boxes) of every page that isn't on screen. It is read again
    /// whenever it's needed; Settings → Performance optimization → "Text kept after a search" keeps it.</summary>
    public void TrimText()
    {
        if (_settings.Perf.KeepPageText) return;
        PdfDocument doc;
        try { doc = Doc; } catch { return; }
        var keep = _live.Keys.ToArray();
        _ = PdfWorker.Shared.Run(() => { try { doc.TrimPageTexts(keep); } catch { } }, background: true);
    }

    /// <summary>Settings → Performance optimization changed: what concerns this view takes effect now.</summary>
    public void ApplyPerf()
    {
        InvalidateAll();          // base pictures and the sharp layer, at their new sizes
        ApplyScrubberSetting();
        if (!_settings.Perf.Peek) HidePeek();
        if (!_settings.Perf.FlyThrough) EndFly();
        ApplyBandSetting();
        TrimText();
    }

    /// <summary>The document was let go (<paramref name="sleeping"/>: everything read from it goes too) or replaced by
    /// the same file just saved (the scrubber's marks and pictures stay; a reading of the marks still going starts again).</summary>
    private void ResetExtras(bool sleeping)
    {
        HidePeek();
        _hoverLink = null;
        _hoverLinkEl = null;
        _linkDown = null;
        EndFly();
        EndPulse();
        CancelSwipe();
        if (sleeping) { ResetScrubber(); return; }
        _marksGen++;
        _thumbGen++;
        _thumbPending.Clear();
        if (!_marksComplete)
        {
            _markData = null;
            if (ScrubOn && IsVisible) _marksStart.Start();
        }
    }
}
