using System.Text;

namespace Rodspaette.Core;

/// <summary>
/// Reads the outline's links with the app's own parser, for what PDFium can't follow: a go-to action whose type is
/// stored as a reference to a name (some iText files; PDFium calls those "unsupported"), a page given as a number,
/// a named destination. It also finds links that an older Rødspætte dropped: before 3.01, saving bookmarks rewrote
/// the outline with only the links PDFium understood. Those links are still in the file's earlier revisions.
/// Walks /Outlines the way PDFium does (First, then Next), so its items line up with PDFium's.
/// </summary>
public static class OutlineLinks
{
    private const int MaxRevisions = 8;   // earlier revisions looked at for lost links

    private sealed class Node
    {
        public string Title = "";
        public int Obj = -1;
        public bool HasLink;   // any /Dest or /A, understood or not
        public int Page = -1;
        public double? Top;
        public List<Node> Children = new();
    }

    /// <summary>Fills in what PDFium left out of <paramref name="items"/> (the outline as PDFium read it): each item's
    /// source object, the page (and position) of links PDFium couldn't follow, and links lost to an older Rødspætte.
    /// Returns how many lost links came back. Best effort: on any trouble the outline stays as PDFium read it.</summary>
    public static int Fill(List<OutlineItem> items, byte[] pdf)
    {
        try
        {
            var parser = new PdfMiniParser(pdf);
            if (parser.Trailer["Encrypt"] != null) return 0;   // its strings would need decrypting
            var pages = PageIndexByObject(parser);
            var nodes = ReadOutline(parser, pages);
            if (nodes == null) return 0;
            var linkless = new List<OutlineItem>();
            Match(items, nodes, pages.Count, linkless);
            return linkless.Count > 0 ? Recover(items, linkless, pdf, pages) : 0;
        }
        catch (Exception) { return 0; }
    }

    // ------------------------------------------------------------------ reading

    private static Dictionary<int, int> PageIndexByObject(PdfMiniParser p)
    {
        var map = new Dictionary<int, int>();
        var visited = new HashSet<int>();
        void Walk(PObj node, int depth)
        {
            if (depth > 64 || (node is PRef r && !visited.Add(r.Num))) return;
            if (p.Resolve(node) is not PDict d) return;
            if (p.Resolve(d["Kids"]) is PArray kids) { foreach (var k in kids.Items) Walk(k, depth + 1); }
            else if (node is PRef pr) map.TryAdd(pr.Num, map.Count);
        }
        if (p.Resolve(p.Trailer["Root"]) is PDict catalog) Walk(catalog["Pages"] ?? PNull.I, 0);
        return map;
    }

    private static List<Node>? ReadOutline(PdfMiniParser p, Dictionary<int, int> pages)
    {
        if (p.Resolve(p.Trailer["Root"]) is not PDict catalog || p.Resolve(catalog["Outlines"]) is not PDict outlines) return null;
        var names = new NamedDests(p, catalog);
        int total = 0;
        return Read(p, outlines["First"], 0, pages, names, ref total);
    }

    private static List<Node> Read(PdfMiniParser p, PObj? first, int depth, Dictionary<int, int> pages, NamedDests names, ref int total)
    {
        var list = new List<Node>();
        if (depth > 32) return list;
        var seen = new HashSet<int>();
        var cur = first;
        while (cur is PRef r && total < 20000 && seen.Add(r.Num) && p.Resolve(r) is PDict d)
        {
            total++;
            var n = new Node
            {
                Obj = r.Num,
                Title = p.Resolve(d["Title"]) is PStr s ? PageNumbering.DecodeText(s.Bytes).Trim() : "",
                HasLink = d["Dest"] != null || d["A"] != null,
            };
            PObj? dest = d["Dest"] != null ? p.Resolve(d["Dest"]) : null;
            if (dest == null && p.Resolve(d["A"]) is PDict a && p.Resolve(a["S"]) is PName { V: "GoTo" }) dest = p.Resolve(a["D"]);
            if (dest != null) (n.Page, n.Top) = Target(p, dest, pages, names);
            n.Children = Read(p, d["First"], depth + 1, pages, names, ref total);
            list.Add(n);
            cur = d["Next"];
        }
        return list;
    }

    /// <summary>The page index (and PDF y, if the destination has one) a destination points to.</summary>
    private static (int page, double? top) Target(PdfMiniParser p, PObj dest, Dictionary<int, int> pages, NamedDests names)
    {
        dest = p.Resolve(dest);
        if (dest is PName or PStr) dest = names.Find(dest) ?? PNull.I;   // a named destination
        if (dest is PDict dd) dest = p.Resolve(dd["D"]);                 // (which can be a dictionary holding it)
        if (dest is not PArray arr || arr.Items.Count == 0) return (-1, null);
        int page = arr.Items[0] switch
        {
            PRef r => pages.TryGetValue(r.Num, out int i) ? i : -1,
            PNum num when num.Int >= 0 && num.Int < pages.Count => num.Int,   // some files give the page as a number
            _ => -1,
        };
        double? top = null;
        if (arr.Items.Count > 1 && p.Resolve(arr.Items[1]) is PName mode)
        {
            int k = mode.V switch { "XYZ" => 3, "FitH" or "FitBH" => 2, _ => -1 };
            if (k > 0 && arr.Items.Count > k && p.Resolve(arr.Items[k]) is PNum y) top = y.Value;
        }
        return (page, top);
    }

    private sealed class NamedDests
    {
        private readonly PdfMiniParser _p;
        private readonly PDict? _dests;   // PDF 1.1: a dictionary in the catalog
        private readonly PObj? _tree;     // PDF 1.2 on: a name tree under /Names
        private Dictionary<string, PObj>? _flat;

        public NamedDests(PdfMiniParser p, PDict catalog)
        {
            _p = p;
            _dests = p.Resolve(catalog["Dests"]) as PDict;
            _tree = (p.Resolve(catalog["Names"]) as PDict)?["Dests"];
        }

        public PObj? Find(PObj key)
        {
            string k = key is PName n ? n.V : Encoding.Latin1.GetString(((PStr)key).Bytes);
            if (_dests?[k] is { } v) return _p.Resolve(v);
            if (_tree == null) return null;
            _flat ??= Flatten(_tree);
            return _flat.TryGetValue(k, out var found) ? _p.Resolve(found) : null;
        }

        private Dictionary<string, PObj> Flatten(PObj tree)
        {
            var map = new Dictionary<string, PObj>();
            var seen = new HashSet<int>();
            void Walk(PObj node, int depth)
            {
                if (depth > 32 || (node is PRef r && !seen.Add(r.Num)) || _p.Resolve(node) is not PDict d) return;
                if (_p.Resolve(d["Names"]) is PArray a)
                    for (int i = 0; i + 1 < a.Items.Count; i += 2)
                        if (_p.Resolve(a.Items[i]) is PStr s) map.TryAdd(Encoding.Latin1.GetString(s.Bytes), a.Items[i + 1]);
                if (_p.Resolve(d["Kids"]) is PArray kids) foreach (var kid in kids.Items) Walk(kid, depth + 1);
            }
            Walk(tree, 0);
            return map;
        }
    }

    // ------------------------------------------------------------------ matching

    /// <summary>Walks PDFium's items and the parsed ones side by side. Each item learns its source object, and an
    /// item PDFium found no target for takes the parsed one. Items with no link at all are collected.</summary>
    private static void Match(List<OutlineItem> items, List<Node> nodes, int pageCount, List<OutlineItem> linkless)
    {
        for (int i = 0; i < items.Count && i < nodes.Count; i++)
        {
            var (it, n) = (items[i], nodes[i]);
            if (!SameTitle(it.Title, n.Title)) return;   // out of step: leave the rest as PDFium read it
            it.SourceObj = n.Obj;
            if (it.PageIndex < 0 && it.Uri == null)
            {
                if (n.Page >= 0 && n.Page < pageCount) { it.PageIndex = n.Page; it.PdfTop = n.Top; }
                else if (!n.HasLink) linkless.Add(it);
            }
            Match(it.Children, n.Children, pageCount, linkless);
        }
    }

    /// <summary>Titles compared on their letters and digits only, as PDFium and this parser can decode the odd
    /// character differently (empty: no letters or digits to compare, taken as the same).</summary>
    public static bool SameTitle(string a, string b)
    {
        string ka = Key(a), kb = Key(b);
        return ka.Length == 0 || kb.Length == 0 || ka == kb;
    }

    private static string Key(string s) => new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>A title as part of an item's place in the outline: its letters and digits (or, with none, the title).</summary>
    private static string PathKey(string title) { string k = Key(title); return k.Length > 0 ? k : title.Trim(); }

    // ------------------------------------------------------------------ recovering lost links

    /// <summary>Items with no link at all may have lost it to an older Rødspætte. The newest earlier revision with an
    /// item at the same place (the same titles from the top) and a link gives it back.</summary>
    private static int Recover(List<OutlineItem> items, List<OutlineItem> linkless, byte[] pdf, Dictionary<int, int> pages)
    {
        var paths = new Dictionary<OutlineItem, string>();
        void PathOf(List<OutlineItem> list, string prefix)
        {
            var count = new Dictionary<string, int>();
            foreach (var it in list)
            {
                string key = prefix + "\u0001" + PathKey(it.Title);
                count[key] = count.GetValueOrDefault(key) + 1;
                string path = key + "\u0002" + count[key];   // the second item of the same name at the same place, and so on
                paths[it] = path;
                PathOf(it.Children, path);
            }
        }
        PathOf(items, "");
        var wanted = new HashSet<OutlineItem>(linkless);
        int recovered = 0;
        foreach (int end in RevisionEnds(pdf).AsEnumerable().Reverse().Take(MaxRevisions))
        {
            List<Node>? old;
            try
            {
                var p = new PdfMiniParser(pdf.AsSpan(0, end).ToArray());
                old = ReadOutline(p, pages);   // page objects keep their numbers from revision to revision
            }
            catch (Exception) { continue; }
            if (old == null) continue;
            var found = new Dictionary<string, Node>();
            void Index(List<Node> list, string prefix)
            {
                var count = new Dictionary<string, int>();
                foreach (var n in list)
                {
                    string key = prefix + "\u0001" + PathKey(n.Title);
                    count[key] = count.GetValueOrDefault(key) + 1;
                    string path = key + "\u0002" + count[key];
                    if (n.Page >= 0) found.TryAdd(path, n);
                    Index(n.Children, path);
                }
            }
            Index(old, "");
            foreach (var it in wanted.ToList())
            {
                if (!found.TryGetValue(paths[it], out var n)) continue;
                it.PageIndex = n.Page;
                it.PdfTop = n.Top;
                wanted.Remove(it);
                recovered++;
            }
            if (wanted.Count == 0) break;
        }
        return recovered;
    }

    /// <summary>Where each revision but the last ends (just past its %%EOF line), oldest first.</summary>
    private static List<int> RevisionEnds(byte[] pdf)
    {
        var ends = new List<int>();
        var marker = "%%EOF"u8;
        int from = 0;
        while (true)
        {
            int i = pdf.AsSpan(from).IndexOf(marker);
            if (i < 0) break;
            int end = from + i + marker.Length;
            while (end < pdf.Length && (pdf[end] == '\r' || pdf[end] == '\n')) end++;
            ends.Add(end);
            from = end;
        }
        if (ends.Count > 0 && ends[^1] >= pdf.Length - 32) ends.RemoveAt(ends.Count - 1);   // the current revision
        return ends;
    }
}
