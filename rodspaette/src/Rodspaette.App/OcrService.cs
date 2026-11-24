using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rodspaette.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;
using OcrWord = Rodspaette.Core.OcrWord;

namespace Rodspaette.App;

/// <summary>
/// Background text recognition with the OCR engine built into Windows (offline).
/// Only pages without a text layer that contain images are processed.
/// </summary>
public static class OcrService
{
    private static OcrEngine? _engine;
    private static bool _triedCreate;

    private static OcrEngine? Engine
    {
        get
        {
            if (_triedCreate) return _engine;
            _triedCreate = true;
            try
            {
                _engine = OcrEngine.TryCreateFromUserProfileLanguages();
                if (_engine == null)
                {
                    foreach (var lang in OcrEngine.AvailableRecognizerLanguages)
                    {
                        _engine = OcrEngine.TryCreateFromLanguage(lang);
                        if (_engine != null) break;
                    }
                }
            }
            catch { _engine = null; }
            return _engine;
        }
    }

    public static bool Available => Engine != null;

    /// <summary>Runs OCR over every scanned page of a tab (pages recognised before are kept). Reports progress and each
    /// finished page; returns how many pages have recognised words (new or kept), or -1 if there's no engine.</summary>
    public static async Task<int> RunAsync(DocumentTab tab, Action<int> pageDone, Action<string> status)
    {
        var token = tab.OcrCancel.Token;
        var engine = Engine;
        if (engine == null) return -1;
        int n = tab.Doc.PageCount;
        var todo = new List<int>();
        for (int i = 0; i < n && !token.IsCancellationRequested; i++)
        {
            await WhileAsleep(tab, token);
            int page = i;
            var doc = tab.Doc;
            bool needs;
            try { needs = await PdfWorker.Shared.Run(() => doc.NeedsOcr(page), background: true); }
            catch { if (tab.Asleep) i--; continue; }   // (it went to sleep: that page again, once it wakes)
            if (needs && !tab.OcrWords.ContainsKey(page)) todo.Add(page);
        }
        if (todo.Count == 0 || token.IsCancellationRequested) return tab.OcrWords.Count;

        for (int done = 0; done < todo.Count; done++)
        {
            if (token.IsCancellationRequested) return tab.OcrWords.Count;
            await WhileAsleep(tab, token);
            int page = todo[done];
            status($"recognising text {done + 1}/{todo.Count}");
            try
            {
                var doc = tab.Doc; // may have been replaced by a save, or by waking
                var size = doc.GetPageSize(page);
                double scale = Math.Min(300.0 / 72.0, (OcrEngine.MaxImageDimension - 2) / Math.Max(size.Width, size.Height));
                int w = Math.Max(1, (int)(size.Width * scale)), h = Math.Max(1, (int)(size.Height * scale));
                var px = await PdfWorker.Shared.Run(() => doc.Render(page, scale, 0, 0, w, h, annotations: false), background: true);
                var words = await Recognize(engine, px, w, h, scale);
                if (token.IsCancellationRequested) return tab.OcrWords.Count;
                tab.OcrWords[page] = words;
                var text = OcrText.FromWords(page, words);
                var current = tab.Doc;
                await PdfWorker.Shared.Run(() => current.SetOcrText(page, text), background: true);
                pageDone(page);
            }
            catch { if (tab.Asleep && !token.IsCancellationRequested) done--; }   // (asleep meanwhile: that page again once it wakes; else skip it)
        }
        status("");
        return tab.OcrWords.Count;
    }

    /// <summary>A file that isn't loaded (its group isn't the active one) waits until it is.</summary>
    private static async Task WhileAsleep(DocumentTab tab, CancellationToken token)
    {
        while (tab.Asleep && !token.IsCancellationRequested)
        {
            try { await Task.Delay(500, token); } catch (OperationCanceledException) { return; }
        }
    }

    private static async Task<List<OcrWord>> Recognize(OcrEngine engine, byte[] bgra, int w, int h, double scale)
    {
        var buffer = CryptographicBuffer.CreateFromByteArray(bgra);
        using var color = SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
        using var gray = SoftwareBitmap.Convert(color, BitmapPixelFormat.Gray8);
        var result = await engine.RecognizeAsync(gray);
        var words = new List<OcrWord>();
        int lineId = 0;
        foreach (var line in result.Lines)
        {
            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                words.Add(new OcrWord(word.Text, new ViewRect(r.X / scale, r.Y / scale, r.Width / scale, r.Height / scale), lineId));
            }
            lineId++;
        }
        return words;
    }

    /// <summary>Re-attaches stored OCR results to a freshly loaded document (after saving).</summary>
    public static async Task Reattach(DocumentTab tab)
    {
        var doc = tab.Doc;
        foreach (var (page, words) in tab.OcrWords.ToList())
        {
            var text = OcrText.FromWords(page, words);
            await PdfWorker.Shared.Run(() => doc.SetOcrText(page, text));
        }
    }
}
