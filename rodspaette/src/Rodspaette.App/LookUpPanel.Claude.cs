using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Rodspaette.App;

/// <summary>
/// Claude in Look up (5.04, Settings → "Claude in Look up"): a Claude tab beside Google in the same box. It is
/// claude.ai itself, in the same Edge profile as Google, so the sign-in and claude.ai's own choices (the model, among
/// them) stay. The box remembers the chat it was on and opens there again, also after the engine was let go or the app
/// restarted; the chooser (New chat, recent chats, projects and their threads) only shows when asked for, or the first
/// time. Text selected in the PDF goes into the message box, quoted, and is not sent.
/// </summary>
public sealed partial class LookUpPanel
{
    private const string NewChatUrl = "https://claude.ai/new";
    private const string ListMessage = "rodspaette:claude:";
    private const string ChatsIcon = "M4 6h16 M4 12h16 M4 18h10";

    private static readonly Regex ClaudeHost = new(
        @"(^|\.)claude\.ai$|(^|\.)anthropic\.com$|^accounts\.google\.com$|^accounts\.youtube\.com$|^appleid\.apple\.com$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ChatPath = new(@"^/(chat|project)/[0-9a-f-]{8,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Reads the signed-in account's recent chats and projects (with their threads) from claude.ai, in the
    /// page, and posts them back. Any failure (signed out, or claude.ai changed) posts {"error":true}: the chooser then
    /// offers claude.ai's own Chats and Projects pages instead.</summary>
    private const string ListScript = """
        (async () => {
          const post = o => chrome.webview.postMessage('rodspaette:claude:' + JSON.stringify(o));
          try {
            const j = async u => { const r = await fetch(u, { credentials: 'include' }); if (!r.ok) throw r.status; return r.json(); };
            const orgs = await j('/api/organizations');
            const org = (orgs.find(o => (o.capabilities || []).includes('chat')) || orgs[0]).uuid;
            const base = '/api/organizations/' + org;
            const by = (a, b) => String(b.updated_at || '').localeCompare(String(a.updated_at || ''));
            const one = c => ({ id: c.uuid, name: c.name || '', at: c.updated_at || '' });
            const chats = await j(base + '/chat_conversations?limit=40');
            let projects = [];
            try { projects = (await j(base + '/projects')).filter(p => !p.archived_at).sort(by).slice(0, 12); } catch (e) { }
            const threads = await Promise.all(projects.map(p => j(base + '/projects/' + p.uuid + '/conversations').catch(() => [])));
            post({
              chats: chats.filter(c => !c.project_uuid && !c.project).sort(by).slice(0, 6).map(one),
              projects: projects.map((p, i) => ({ id: p.uuid, name: p.name || '', at: p.updated_at || '', threads: (threads[i] || []).sort(by).slice(0, 6).map(one) }))
            });
          } catch (e) { post({ error: true }); }
        })();
        """;

    /// <summary>Puts text at the end of claude.ai's message box (waiting up to 15 s for it to appear), without sending.</summary>
    private const string DraftScript = """
        (t => {
          let n = 0;
          const go = () => {
            const el = document.querySelector('div.ProseMirror[contenteditable="true"]')
                    || document.querySelector('[contenteditable="true"]') || document.querySelector('textarea');
            if (!el) { if (++n < 60) setTimeout(go, 250); return; }
            el.focus();
            if (el.tagName === 'TEXTAREA') { el.value = (el.value ? el.value + ' ' : '') + t; el.dispatchEvent(new Event('input', { bubbles: true })); return; }
            const s = window.getSelection(); s.selectAllChildren(el); s.collapseToEnd();
            document.execCommand('insertText', false, (el.innerText.trim() ? ' ' : '') + t);
          };
          go();
        })(__TEXT__);
        """;

    private RadioButton _tabGoogle = null!, _tabClaude = null!;
    private Grid _tabs = null!;
    private Button _chatsButton = null!;
    private Border _chooser = null!;
    private StackPanel _chooserList = null!;
    private string? _draft;          // selected text waiting to go into Claude's message box
    private bool _listWanted;        // the chooser waits for the Claude page to load before it asks for the lists
    private string? _expanded;       // the project whose threads the chooser shows
    private bool _switching;

    private string ClaudeStartUrl => _s.ClaudeLastUrl ?? NewChatUrl;
    private bool ChooserOpen => _chooser.Visibility == Visibility.Visible;

    // ================================================================= Google | Claude
    private Grid BuildTabs()
    {
        string group = "lookuptab" + GetHashCode().ToString(CultureInfo.InvariantCulture);
        _tabGoogle = new RadioButton { GroupName = group, Content = "Google", MinWidth = 70 };
        _tabClaude = new RadioButton { GroupName = group, Content = "Claude", MinWidth = 70 };
        _tabGoogle.SetResourceReference(StyleProperty, "SegButton");
        _tabClaude.SetResourceReference(StyleProperty, "SegButton");
        _tabGoogle.Checked += (_, _) => { if (!_switching) SwitchTo(_google); };
        _tabClaude.Checked += (_, _) => { if (!_switching) SwitchTo(_claude); };
        var seg = new Border
        {
            CornerRadius = new CornerRadius(9), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _tabGoogle, _tabClaude } },
        };
        seg.SetResourceReference(Border.BackgroundProperty, "B.Seg");

        var icon = new IconView { Data = ChatsIcon, Width = 16, Height = 16 };
        icon.SetResourceReference(IconView.IconBrushProperty, "B.Text2");
        _chatsButton = new Button
        {
            Content = icon, Padding = new Thickness(8, 6, 8, 6), HorizontalAlignment = HorizontalAlignment.Right,
            ToolTip = "Chats and projects", Visibility = Visibility.Collapsed,
        };
        _chatsButton.SetResourceReference(StyleProperty, "RowButton");
        _chatsButton.Click += (_, _) => { if (ChooserOpen) HideChooser(); else ShowChooser(); };

        _tabs = new Grid { Margin = new Thickness(0, 0, 0, 5), Children = { seg, _chatsButton } };
        _tabs.Visibility = _s.LookUpClaude ? Visibility.Visible : Visibility.Collapsed;
        return _tabs;
    }

    /// <summary>Shows a pane (the other keeps its page, hidden).</summary>
    private void ShowTab(Pane p)
    {
        if (!_s.LookUpClaude) p = _google;
        _cur = p;
        _switching = true;
        (p.Claude ? _tabClaude : _tabGoogle).IsChecked = true;
        _switching = false;
        _google.Web.Visibility = !p.Claude && !_google.Failed ? Visibility.Visible : Visibility.Collapsed;
        _claude.Web.Visibility = p.Claude && !_claude.Failed ? Visibility.Visible : Visibility.Collapsed;
        _missing.Visibility = p.Failed ? Visibility.Visible : Visibility.Collapsed;
        _chatsButton.Visibility = p.Claude ? Visibility.Visible : Visibility.Collapsed;
        if (!p.Claude) _chooser.Visibility = Visibility.Collapsed;
    }

    /// <summary>The Google | Claude switch: the box changes page and remembers which one it was on.</summary>
    private void SwitchTo(Pane p)
    {
        ShowTab(p);
        _s.LookUpTab = p.Claude ? "claude" : "google";
        _s.Save();
        if (!_open) return;
        Start(p);
        if (p.Claude) OpenClaude("");
        else if (!_google.HasPage) Navigate(_google, HomeUrl);
        FocusPage();
    }

    /// <summary>Settings → "Claude in Look up" turned on or off.</summary>
    public void ClaudeChanged()
    {
        _tabs.Visibility = _s.LookUpClaude ? Visibility.Visible : Visibility.Collapsed;
        if (_s.LookUpClaude) return;
        _draft = null;
        if (_cur.Claude)
        {
            ShowTab(_google);
            if (_open) { Start(_google); if (!_google.HasPage) Navigate(_google, HomeUrl); FocusPage(); }
        }
        ReleasePane(_claude);
    }

    // ================================================================= Claude
    /// <summary>The Claude tab opens (or text is looked up in it): back at the chat it was on; text goes in its message box.</summary>
    private void OpenClaude(string q)
    {
        if (q.Length > 0) _draft = "“" + q + "” ";
        if (!_claude.HasPage)
        {
            Navigate(_claude, ClaudeStartUrl);
            if (_s.ClaudeLastUrl == null) ShowChooser();   // the first time: pick where
        }
        else if (!_claude.Loading && !ChooserOpen) PutDraft();
    }

    private void ClaudeLoaded()
    {
        if (_listWanted) RequestList();
        if (!ChooserOpen) PutDraft();
    }

    private async void PutDraft()
    {
        if (_draft == null || !_claude.Ready) return;
        var script = DraftScript.Replace("__TEXT__", JsonSerializer.Serialize(_draft));
        _draft = null;
        try { await _claude.Web.CoreWebView2.ExecuteScriptAsync(script); } catch { }
    }

    /// <summary>Keeps the chat (or project) the Claude page is on, so the box opens there next time.</summary>
    private void RememberChat(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !u.Host.Equals("claude.ai", StringComparison.OrdinalIgnoreCase)) return;
        if (!ChatPath.IsMatch(u.AbsolutePath) && u.AbsolutePath != "/new") return;
        var keep = u.GetLeftPart(UriPartial.Path);
        if (keep == _s.ClaudeLastUrl) return;
        _s.ClaudeLastUrl = keep;
        _s.Save();
    }

    // ================================================================= the chooser
    private Border BuildChooser()
    {
        _chooserList = new StackPanel { Margin = new Thickness(14, 12, 14, 14) };
        _chooser = new Border
        {
            Visibility = Visibility.Collapsed,
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _chooserList },
        };
        _chooser.SetResourceReference(Border.BackgroundProperty, "B.Card");
        return _chooser;
    }

    private void ShowChooser()
    {
        _chooser.Visibility = Visibility.Visible;
        FillChooser(null);
        RequestList();
    }

    /// <summary>Hides the chooser; false if it wasn't showing.</summary>
    private bool HideChooser()
    {
        if (!ChooserOpen) return false;
        _chooser.Visibility = Visibility.Collapsed;
        if (!_claude.Loading) PutDraft();
        FocusPage();
        return true;
    }

    private async void RequestList()
    {
        _listWanted = false;
        if (!ChooserOpen) return;
        if (!_claude.Ready || _claude.Loading) { _listWanted = true; return; }
        try { await _claude.Web.CoreWebView2.ExecuteScriptAsync(ListScript); } catch { FillChooser("{\"error\":true}"); }
    }

    private void Pick(string url)
    {
        _chooser.Visibility = Visibility.Collapsed;
        Navigate(_claude, url);   // the draft goes in once it has loaded
        FocusPage();
    }

    private sealed record Item(string Id, string Name, DateTime? At);
    private sealed record Project(Item Self, List<Item> Threads);

    /// <summary>Lays the chooser out: null = still loading; otherwise the JSON the list script posted.</summary>
    private void FillChooser(string? json)
    {
        if (!ChooserOpen) return;
        var list = _chooserList;
        list.Children.Clear();

        if (_draft is string d)
        {
            var quote = new TextBlock { Text = d.Trim(), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 58, FontSize = 12.5 };
            quote.SetResourceReference(TextBlock.ForegroundProperty, "B.Text2");
            var box = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 12), Child = quote };
            box.SetResourceReference(Border.BackgroundProperty, "B.Seg");
            list.Children.Add(box);
        }

        var fresh = new Button { Content = "New chat", Height = 36, HorizontalAlignment = HorizontalAlignment.Stretch };
        fresh.SetResourceReference(StyleProperty, "AccentButton");
        fresh.Click += (_, _) => Pick(NewChatUrl);
        list.Children.Add(fresh);

        if (json == null) { list.Children.Add(Muted("Loading…", new Thickness(4, 16, 0, 0))); return; }

        List<Item> chats = new();
        List<Project> projects = new();
        bool ok = false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("error", out _))
            {
                ok = true;
                if (root.TryGetProperty("chats", out var cs)) chats = cs.EnumerateArray().Select(ReadItem).ToList();
                if (root.TryGetProperty("projects", out var ps))
                    projects = ps.EnumerateArray().Select(p => new Project(ReadItem(p),
                        p.TryGetProperty("threads", out var ts) ? ts.EnumerateArray().Select(ReadItem).ToList() : new())).ToList();
            }
        }
        catch { ok = false; }

        if (!ok)
        {
            list.Children.Add(Row("Chats", null, () => Pick("https://claude.ai/recents"), new Thickness(0, 12, 0, 0)));
            list.Children.Add(Row("Projects", null, () => Pick("https://claude.ai/projects"), default));
            return;
        }

        if (chats.Count > 0)
        {
            list.Children.Add(Heading("CONTINUE CHAT"));
            foreach (var c in chats) list.Children.Add(Row(Title(c), Age(c.At), () => Pick("https://claude.ai/chat/" + c.Id), default));
            list.Children.Add(Row("All chats", null, () => Pick("https://claude.ai/recents"), default, link: true));
        }

        if (projects.Count > 0)
        {
            list.Children.Add(Heading("PROJECTS"));
            var last = _s.ClaudeLastUrl ?? "";
            _expanded ??= projects.FirstOrDefault(p => last.Contains(p.Self.Id, StringComparison.OrdinalIgnoreCase) ||
                                                      p.Threads.Any(t => last.Contains(t.Id, StringComparison.OrdinalIgnoreCase)))?.Self.Id
                          ?? projects[0].Self.Id;
            foreach (var p in projects) list.Children.Add(ProjectBlock(p, json));
        }
    }

    private UIElement ProjectBlock(Project p, string json)
    {
        bool open = p.Self.Id == _expanded;
        var block = new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 6) };
        if (open) block.SetResourceReference(Border.BorderBrushProperty, "B.Hair");
        else block.BorderBrush = Brushes.Transparent;
        var stack = new StackPanel();
        block.Child = stack;

        var add = new Button { Content = "+ New thread", Padding = new Thickness(8, 4, 8, 4), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
        add.SetResourceReference(StyleProperty, "RowButton");
        add.SetResourceReference(Control.ForegroundProperty, "B.Accent");
        add.Click += (_, _) => Pick("https://claude.ai/project/" + p.Self.Id);
        DockPanel.SetDock(add, Dock.Right);
        var name = new TextBlock { Text = (open ? "▾  " : "▸  ") + Title(p.Self), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var toggle = new Button { Content = name, Padding = new Thickness(8, 7, 8, 7) };
        toggle.SetResourceReference(StyleProperty, "RowButton");
        toggle.Click += (_, _) => { _expanded = open ? "" : p.Self.Id; FillChooser(json); };
        stack.Children.Add(new DockPanel { Children = { add, toggle } });

        if (open)
            foreach (var t in p.Threads)
                stack.Children.Add(Row(Title(t), Age(t.At), () => Pick("https://claude.ai/chat/" + t.Id), new Thickness(14, 0, 0, 0)));
        return block;
    }

    private static Item ReadItem(JsonElement e)
    {
        string S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        DateTime? at = DateTime.TryParse(S("at"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        return new Item(S("id"), S("name"), at);
    }

    private static string Title(Item i) => string.IsNullOrWhiteSpace(i.Name) ? "Untitled" : i.Name.Trim();

    /// <summary>"Now", "2 h", "Yesterday", "Mon", "12 Nov".</summary>
    private static string Age(DateTime? at)
    {
        if (at is not DateTime t) return "";
        var local = t.ToLocalTime();
        var span = DateTime.Now - local;
        if (span.TotalMinutes < 60) return span.TotalMinutes < 1 ? "Now" : $"{(int)span.TotalMinutes} min";
        if (local.Date == DateTime.Today) return $"{(int)span.TotalHours} h";
        if (local.Date == DateTime.Today.AddDays(-1)) return "Yesterday";
        if (span.TotalDays < 7) return local.ToString("ddd", CultureInfo.CurrentCulture);
        return local.ToString("d MMM", CultureInfo.CurrentCulture);
    }

    private static TextBlock Heading(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 16, 0, 4) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "B.Muted");
        return t;
    }

    private static TextBlock Muted(string text, Thickness margin)
    {
        var t = new TextBlock { Text = text, FontSize = 12.5, Margin = margin };
        t.SetResourceReference(TextBlock.ForegroundProperty, "B.Muted");
        return t;
    }

    private static Button Row(string text, string? right, Action click, Thickness margin, bool link = false)
    {
        var dock = new DockPanel();
        if (!string.IsNullOrEmpty(right))
        {
            var r = new TextBlock { Text = right, FontSize = 12, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            r.SetResourceReference(TextBlock.ForegroundProperty, "B.Muted");
            DockPanel.SetDock(r, Dock.Right);
            dock.Children.Add(r);
        }
        var l = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = link ? 12 : 13 };
        if (link) l.SetResourceReference(TextBlock.ForegroundProperty, "B.Accent");
        dock.Children.Add(l);
        var b = new Button { Content = dock, Margin = margin, Padding = new Thickness(8, 7, 8, 7) };
        b.SetResourceReference(StyleProperty, "RowButton");
        b.Click += (_, _) => click();
        return b;
    }
}
