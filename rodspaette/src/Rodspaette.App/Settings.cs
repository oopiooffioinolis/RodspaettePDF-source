using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rodspaette.App;

public sealed class RecentFile
{
    public string Path { get; set; } = "";
    public int Page { get; set; }
    public DateTime Opened { get; set; }
}

/// <summary>A named, coloured set of files, kept between sessions: shown as one box in the tabs list, and opened or
/// closed all at once. A file is in one group at most.</summary>
public sealed class DocGroup
{
    public string Name { get; set; } = "Group";
    public string Color { get; set; } = "#F5B841";
    public List<string> Files { get; set; } = new();   // full paths, in the order they're listed
    public List<string[]> Pairs { get; set; } = new();  // its files shown side by side (left, right), to show so again when it opens
    public bool Has(string path) => Files.Any(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Settings → Performance optimization…: the parts of the app that cost the most memory or time, each of
/// which can be turned off. On means the part works as usual; off means it is turned off (or made lighter).</summary>
public sealed class PerfSettings
{
    public bool LookUp { get; set; } = true;            // Look up (its Edge engine starts the first time it opens)
    public bool LoadWholeGroup { get; set; } = true;    // off: only the files on screen stay loaded, not their whole group
    public bool KeepPageText { get; set; }              // on: a page's text stays in memory after a search reads it
    public bool SharpPages { get; set; } = true;        // off: pages are drawn at a lower resolution
    public bool FullRewriteSave { get; set; }           // on: every save rewrites the whole file (off: only the changes are added)
    public bool Scrubber { get; set; } = true;          // the page scrubber along the right edge
    public bool Peek { get; set; } = true;              // previews of a link's target
    public bool FlyThrough { get; set; } = true;        // long jumps zoom out, glide and zoom back in
    public bool ReadingBand { get; set; } = true;       // the reading band can be turned on
    public bool AutosaveBigFiles { get; set; } = true;  // off: files over 50 MB are only saved when asked
    public bool Ocr { get; set; } = true;               // Recognise text
    public bool LiveSearchBigBooks { get; set; } = true;   // off: in files over 300 pages search waits for Enter
    public bool SharpZoom { get; set; } = true;         // off: zoomed-in pages get a smaller sharp layer

    /// <summary>Files at least this big are "big files" for Autosave.</summary>
    public const long BigFileBytes = 50L * 1024 * 1024;
    /// <summary>Files with at least this many pages are "big books" for search.</summary>
    public const int BigBookPages = 300;
}

public sealed class AppSettings
{
    public PerfSettings Perf { get; set; } = new();
    public bool ReadingBandOn { get; set; }   // the reading band is showing (turned on from Appearance or its shortcut)
    public AppTheme Theme { get; set; } = AppTheme.Light;
    public bool TintPages { get; set; } = true;
    public string? SourceFolder { get; set; }
    public bool AutoSave { get; set; }
    public string[]? MouseMenu { get; set; }
    public bool RestoreSession { get; set; } = true;   // open where I left off
    public List<string> SessionFiles { get; set; } = new();
    public string? SessionActive { get; set; }   // up, right, down, left; null = defaults
    public List<string[]> SessionPairs { get; set; } = new();   // files open side by side (left, right)
    public List<DocGroup> Groups { get; set; } = new();   // the tabs list's groups, open or closed
    public List<RecentFile> Recent { get; set; } = new();
    public double WinLeft { get; set; } = double.NaN;
    public double WinTop { get; set; } = double.NaN;
    public double WinWidth { get; set; } = 1280;
    public double WinHeight { get; set; } = 860;
    public bool ToolbarTransparency { get; set; }   // the tool bar and Look up fade a little while the mouse is away
    public bool LookUpUndocked { get; set; }        // Look up opens beside the mouse and can be moved and resized
    public double? LookUpWidth { get; set; }        // its size in undocked mode (null = 460 x 600)
    public double? LookUpHeight { get; set; }
    public bool LookUpClaude { get; set; }          // Claude in Look up: a Claude tab beside Google (5.04)
    public string? LookUpTab { get; set; }          // the tab Look up was last on: "google" or "claude"
    public string? ClaudeLastUrl { get; set; }      // the Claude chat (or project) it was on; it opens there again
    public double ScrollSpeed { get; set; } = 1.0;   // Settings → Mouse behaviour…: scroll sensitivity (1 = Windows' usual distance)
    public Dictionary<string, string>? Shortcuts { get; set; }   // Settings → Shortcuts…: changed keys only ("" = none)
    public bool Maximized { get; set; } = true;
    public bool TabsPinned { get; set; }
    public bool CollapseInactive { get; set; }                // the switch beside OPEN TABS: groups that aren't active fold up
    public bool LeftPanelVisible { get; set; }   // left panel pinned
    public int LayoutVersion { get; set; } = 2;
    public double ToolbarX { get; set; }
    public double ToolbarY { get; set; }
    public string ToolbarEdge { get; set; } = "bottom";   // the edge the tool bar is docked to: bottom, top, left or right (left and right: upright)
    public int ToolbarHalf { get; set; }                     // split view: 0 the whole reading area, 1 the left half, 2 the right half
    public bool ToolbarTools { get; set; } = true;           // the annotation tools in the tool bar (they're also in the right-click menu)
    public string LeftView { get; set; } = "contents";
    public bool AskedLastActiveClick { get; set; }
    public Dictionary<string, string> ToolColors { get; set; } = new()
    {
        ["highlight"] = "#FFD60A",
        ["underline"] = "#D9480F",
        ["strike"] = "#E5341F",
        ["pen"] = "#E5341F",
        ["note"] = "#FFD60A",
        ["text"] = "#1D1D1F",
    };
    /// <summary>Each markup tool's three colours on the function dial's outer ring, and its colours used most recently first.</summary>
    public Dictionary<string, List<string>> DialColors { get; set; } = new();
    public Dictionary<string, List<string>> DialRecent { get; set; } = new();
    public double PenWidth { get; set; } = 2;
    public double TextSize { get; set; } = 12;
    public bool FitWidth { get; set; } = true;
    public double Zoom { get; set; } = 1.0;

    [JsonIgnore]
    public static string Folder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rødspætte PDF");
    [JsonIgnore]
    private static string FilePath => System.IO.Path.Combine(Folder, "settings.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options);
                if (s != null)
                {
                    var defaults = new AppSettings().ToolColors;
                    foreach (var kv in defaults) if (!s.ToolColors.ContainsKey(kv.Key)) s.ToolColors[kv.Key] = kv.Value;
                    if (s.LayoutVersion < 2) { s.LeftPanelVisible = false; s.TabsPinned = false; s.LayoutVersion = 2; }
                    s.Groups = s.Groups?.Where(g => g is { Files.Count: > 0 }).ToList() ?? new();   // (a group with no files left goes)
                    foreach (var g in s.Groups) g.Pairs ??= new();
                    s.Perf ??= new();
                    s.DialColors ??= new();
                    s.DialRecent ??= new();
                    return s;
                }
            }
        }
        catch { /* corrupt settings: start fresh */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
            File.Move(tmp, FilePath, true);
        }
        catch { /* never crash on settings */ }
    }

    public void Touch(string path, int page)
    {
        var existing = Recent.FirstOrDefault(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing == null) { existing = new RecentFile { Path = path }; Recent.Insert(0, existing); }
        else { Recent.Remove(existing); Recent.Insert(0, existing); }
        existing.Page = page;
        existing.Opened = DateTime.Now;
        if (Recent.Count > 30) Recent.RemoveRange(30, Recent.Count - 30);
    }

    public int LastPage(string path) =>
        Recent.FirstOrDefault(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase))?.Page ?? 0;
}
