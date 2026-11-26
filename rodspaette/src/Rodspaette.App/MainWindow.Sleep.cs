using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Rodspaette.Core;

namespace Rodspaette.App;

/// <summary>The files in no group, folded into one row of the tabs list (the switch beside OPEN TABS, while a group is
/// the active one).</summary>
public sealed class LooseHead
{
    public List<object> Hidden { get; } = new();   // the rows folded into it: files and pairs
    public string Count => Hidden.Sum(u => u is SplitPair ? 2 : 1).ToString();
}

// Only the active group is loaded (since 3.12). The active group is the shown file's group; the files in no group
// count as a group of their own. Every other file sleeps: its PDF is let go (its memory, and the taskbar's preview
// of it), its row says "not loaded", and recognising its text waits. A sleeping file wakes (opens again, at the
// same place) the moment it's shown, and the rest of its group wake one after another after it. A file with unsaved
// changes never sleeps. With the switch beside OPEN TABS on, the list folds up what isn't active: every other group
// down to its first row (click its name to make it the active one), and the files in no group, while a group is
// active, into one row.
public partial class MainWindow
{
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly Dictionary<DocumentTab, Task<PdfDocument?>> _wakes = new();
    private bool _wakingGroup;

    /// <summary>A file is shown (or was, before the home page): its group is the active one.</summary>
    private bool HasActiveGroup => _active != null;

    /// <summary>The active group (null: the files in no group).</summary>
    private DocGroup? ActiveGroup => _active == null ? null : GroupOf(_active);

    /// <summary>Whether a file is to be loaded now.</summary>
    // Settings → Performance optimization → "Files in the active group" off: only the files on screen stay loaded
    private bool ShouldBeAwake(DocumentTab t) => (_s.Perf.LoadWholeGroup && (!HasActiveGroup || GroupOf(t) == ActiveGroup))
        || IsShown(t) || t.Dirty || _saving.Contains(t) || _recognising.Contains(t);

    private void InitSleep()
    {
        _settle.Tick += (_, _) => { _settle.Stop(); SettleSleep(); };
        CollapseSwitch.IsChecked = _s.CollapseInactive;
    }

    /// <summary>The list changed: in a moment, files outside the active group sleep, and its own wake.</summary>
    private void QueueSettle()
    {
        _settle.Stop();
        _settle.Start();
    }

    private void SettleSleep()
    {
        if (_drag != null) { QueueSettle(); return; }   // (not while a file is being dragged)
        bool wake = false;
        foreach (var t in _tabs.ToList())
        {
            if (ShouldBeAwake(t)) wake |= t.Asleep && !t.Missing;
            else if (!t.Asleep) Sleep(t);
        }
        if (wake) _ = WakeGroup();
    }

    private void Sleep(DocumentTab tab)
    {
        if (tab.Asleep || tab.Dirty || IsShown(tab) || _saving.Contains(tab) || _recognising.Contains(tab) || _wakes.ContainsKey(tab)) return;
        tab.Viewer.Release();
        var doc = tab.Doc;
        tab.Sleep();
        _taskbar.Remove(tab);
        _ = PdfWorker.Shared.Run(() => doc.Dispose());
    }

    /// <summary>The active group's sleeping files wake, one after another.</summary>
    private async Task WakeGroup()
    {
        if (_wakingGroup) return;
        _wakingGroup = true;
        try
        {
            while (_tabs.FirstOrDefault(t => t.Asleep && !t.Missing && ShouldBeAwake(t)) is { } next)
                await WakeAsync(next);
        }
        finally { _wakingGroup = false; }
    }

    /// <summary>Opens the sleeping file's PDF again (on other threads: nothing here waits for the window).</summary>
    private static Task<PdfDocument?> LoadAgain(DocumentTab tab)
    {
        var path = tab.FilePath;
        var password = tab.Doc.Password;
        return Task.Run(async () =>
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
                return (PdfDocument?)await PdfWorker.Shared.Run(() => PdfDocument.Open(bytes, password)).ConfigureAwait(false);
            }
            catch { return null; }
        });
    }

    private async Task WakeAsync(DocumentTab tab)
    {
        if (!tab.Asleep) return;
        if (!_wakes.TryGetValue(tab, out var load)) _wakes[tab] = load = LoadAgain(tab);
        PdfDocument? doc;
        try { doc = await load; }
        finally { _wakes.Remove(tab); }
        Attach(tab, doc, shown: false);
    }

    /// <summary>A sleeping file about to be shown wakes now (the window waits the moment it takes to open it).</summary>
    private bool WakeNow(DocumentTab tab)
    {
        if (!tab.Asleep) return true;
        var load = _wakes.TryGetValue(tab, out var running) ? running : LoadAgain(tab);
        PdfDocument? doc;
        try { doc = load.GetAwaiter().GetResult(); } catch { doc = null; }   // (LoadAgain never needs this thread)
        return Attach(tab, doc, shown: true);
    }

    /// <summary>The file's PDF, opened again, goes back in: what it had (recognised text) goes back with it, its page
    /// numbering and bookmarks are read again (in case the file was changed meanwhile), and its pages are drawn
    /// where they were. False: the file couldn't be opened again.</summary>
    private bool Attach(DocumentTab tab, PdfDocument? doc, bool shown)
    {
        if (!tab.Asleep || !_tabs.Contains(tab))   // woken meanwhile, or closed: this copy isn't needed
        {
            if (doc != null && doc != tab.Doc) _ = PdfWorker.Shared.Run(() => doc.Dispose());
            return !tab.Asleep;
        }
        if (doc == null)
        {
            tab.Missing = true;
            tab.Sleep();   // (shows "file not found")
            return false;
        }
        if (!shown && !ShouldBeAwake(tab))   // its group is no longer the active one
        {
            _ = PdfWorker.Shared.Run(() => doc.Dispose());
            return true;
        }
        tab.Wake(doc);
        _ = OcrService.Reattach(tab);
        try { tab.LoadedLabels(PdfWorker.Shared.Run(() => doc.PageLabels()).GetAwaiter().GetResult()); } catch { }
        try
        {
            var (chapters, bookmarks) = OutlineWriter.Split(PdfWorker.Shared.Run(() => doc.GetOutline()).GetAwaiter().GetResult());
            tab.Chapters = chapters;
            tab.Bookmarks = bookmarks;
        }
        catch { }
        tab.Viewer.Reload();
        _taskbar.Add(tab);
        _taskbar.Reorder(_tabs);
        return true;
    }

    /// <summary>Before a file goes on screen (with its pair's other file): it wakes if it sleeps. A file that can't be
    /// opened again (moved, renamed or deleted since) is closed, with a word why; false if that was the file itself.</summary>
    private bool WakeForShow(DocumentTab tab)
    {
        var files = PairOf(tab) is { } p ? new[] { p.Left, p.Right } : new[] { tab };
        foreach (var t in files)
        {
            if (WakeNow(t)) continue;
            Dialogs.Info(this, $"{t.Name} can't be opened again", "It may have been moved, renamed or deleted since it was opened. Its tab closes.");
            _ = CloseTab(t);   // (a sleeping file has no unsaved changes: it closes at once)
            if (t == tab) return false;
        }
        return true;
    }

    // ---------------------------------------------------------------- the list folded up (the switch beside OPEN TABS)

    /// <summary>The rows the list shows: all of them, or, with the switch on, the active group's files, every other group
    /// as its first and last rows only (what's folded into it rides along in its first row), and the files in no group,
    /// while a group is the active one, as one row.</summary>
    private List<object> ShownUnits()
    {
        var all = TabUnits();
        if (!_s.CollapseInactive || !HasActiveGroup) return all;
        var active = ActiveGroup;
        var shown = new List<object>();
        LooseHead? loose = null;
        for (int i = 0; i < all.Count; i++)
        {
            var u = all[i];
            if (u is GroupHead h && h.Group != active)
            {
                int end = all.FindIndex(i + 1, x => x is GroupEnd);
                shown.Add(new GroupHead { Group = h.Group, Open = h.Open, Hidden = all.GetRange(i + 1, end - i - 1) });
                shown.Add(all[end]);
                i = end;
            }
            else if (u is DocumentTab or SplitPair && active != null && UnitGroup(u) == null)
            {
                if (loose == null) shown.Add(loose = new LooseHead());
                loose.Hidden.Add(u);
            }
            else shown.Add(u);
        }
        return shown;
    }

    private void CollapseSwitch_Click(object sender, RoutedEventArgs e)
    {
        _s.CollapseInactive = CollapseSwitch.IsChecked == true;
        _s.Save();
        GlideTabRows();
    }

    /// <summary>Makes a folded group the active one: its file shown last (or its first) is shown.</summary>
    private void ShowGroup(DocGroup? g)
    {
        var file = _recentTabs.FirstOrDefault(t => _tabs.Contains(t) && GroupOf(t) == g) ?? _tabs.FirstOrDefault(t => GroupOf(t) == g);
        if (file == null) return;
        var rest = RowsAtRest(null);
        double height = TabsList.ActualHeight + TabsList.Margin.Bottom;
        Activate(file);   // (the list is rebuilt: the group unfolds, the one active before folds up)
        if (TabsList.IsVisible && _drag == null) GlideRowsFrom(rest, height);
    }

    private void LooseHead_Click(object sender, RoutedEventArgs e)
    {
        _listKeys = true;
        ShowGroup(null);
    }
}
