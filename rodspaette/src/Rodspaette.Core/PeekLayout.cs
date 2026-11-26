using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Rodspaette.Core;

/// <summary>
/// What a reference peek shows of the place a link goes to (4.05). A link names a point on a page, and where that point
/// is depends on how the PDF was made: an equation's link points into the middle of its line, and a figure's at the top
/// of the figure (hyperref today) or at its caption, under the picture (older hyperref, REVTeX and others). So the peek
/// doesn't just cut out the area after the point. It takes the whole text column the point is in (both columns are never
/// mixed in a two-column paper), and:
/// <list type="bullet">
/// <item>when the point is on a figure's caption ("FIG. 2", "Figure 3:", "Fig. 4"…), the picture above it as well:
/// the drawing's lines and shapes, its images and its labels, gathered upwards from the caption;</item>
/// <item>when a picture starts at the point, the whole picture and the caption under it;</item>
/// <item>otherwise the point and what follows it (an equation, a heading, a reference in the bibliography).</item>
/// </list>
/// A rule across the whole text width (a running head's) is never part of a picture. Everything is in view units.
/// </summary>
public static class PeekLayout
{
    /// <summary>A piece of a line of text (as <see cref="TextHelpers.GetRangeRects"/> joins characters) and what it says.</summary>
    public readonly record struct Frag(ViewRect Box, string Text);

    private const double Gap = 26;          // drawing parts further apart than this aren't one picture
    private const double LabelReach = 12;   // text this close to a picture belongs to it (axis labels and the like)
    private const double Reach = 45;        // how far from the point (or the caption) a picture may start
    private const double Below = 150;       // how much a plain peek shows from the point down
    private const double Pad = 8, SidePad = 6;

    private static readonly Regex CaptionStart = new(
        @"^\s*(fig(ure|ura)?s?|abb(ildung)?|scheme|sch[ée]ma|chart|plate)\.?\s*[0-9IVXivx]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsCaption(string text) => CaptionStart.IsMatch(text);

    // ------------------------------------------------------------ links that name only a page
    // Many published papers' links go to a page and nowhere in particular on it. What they point to is in their own
    // words, though ("Fig. 3", "Table 2", "Eq. (12)", "[12]"), and the page has its match: the caption that starts
    // "Fig. 3", the equation numbered (12), the entry [12] in the references.
    private const RegexOptions Ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex FigRef = new(@"\b(fig(ure)?s?|abb(ildung)?)\.?\s*(?<n>\d+)[a-z]?\W*$", Ci);
    private static readonly Regex TabRef = new(@"\btab(le)?s?\.?\s*(?<n>\d+|[ivxlc]+)\W*$", Ci);
    private static readonly Regex EqRef = new(@"\b(eqs?|equations?)\.?\s*\(?\s*(?<n>\d+(\.\d+)*[a-z]?)\s*\)?\W*$", Ci);
    private static readonly Regex EqTag = new(@"^\(\s*(?<n>\d+(\.\d+)*[a-z]?)\s*\)$", Ci);
    private static readonly Regex Number = new(@"^(?<n>\d+(\.\d+)*[a-z]?)\)?$", Ci);
    private static readonly Regex CiteRef = new(@"^\[\s*(?<n>\d+)", Ci);

    /// <summary>What a link's words say it points to: "fig:3", "tab:2", "eq:12", "cite:12", or null.</summary>
    /// <param name="before">The few characters before the link on its line ("see Fig. " when only "3" is the link).</param>
    public static string? Label(string before, string inside)
    {
        string t = inside.Trim(), p = before.TrimEnd();
        if (t.Length == 0 || t.Length > 40) return null;
        if (CiteRef.Match(t) is { Success: true } c) return "cite:" + c.Groups["n"].Value;
        if (p.EndsWith('[') && Number.Match(t) is { Success: true } cn) return "cite:" + cn.Groups["n"].Value.TrimEnd(')');
        string s = p + " " + t;
        if (FigRef.Match(s) is { Success: true } f) return "fig:" + f.Groups["n"].Value;
        if (TabRef.Match(s) is { Success: true } tb) return "tab:" + tb.Groups["n"].Value.ToUpperInvariant();
        if (EqRef.Match(s) is { Success: true } e) return "eq:" + e.Groups["n"].Value;
        if (EqTag.Match(t) is { Success: true } et) return "eq:" + et.Groups["n"].Value;
        if (p.EndsWith('(') && Number.Match(t) is { Success: true } en) return "eq:" + en.Groups["n"].Value;
        return null;
    }

    /// <summary>Where <paramref name="label"/>'s match is on a page (its line's left end and top), or nulls. A figure's
    /// or table's match is its caption ("Fig. 3." or "Fig. 3: …", not a sentence that starts "Fig. 3(b) shows"),
    /// falling back to any line that starts with its name; an equation's is the line its number ends.</summary>
    public static (double? X, double? Y) Find(IReadOnlyList<Frag> frags, string label)
    {
        int colon = label.IndexOf(':');
        if (colon < 0) return (null, null);
        string kind = label[..colon], n = Regex.Escape(label[(colon + 1)..]);
        var tries = kind switch
        {
            "fig" => new[] { $@"^\s*(fig(ure)?s?|abb(ildung)?)\.?\s*{n}(\s*[.:|]|\s+(?-i:[A-Z])|\s*$)",
                             $@"^\s*(fig(ure)?s?|abb(ildung)?)\.?\s*{n}([^0-9]|$)" },
            "tab" => new[] { $@"^\s*tab(le)?s?\.?\s*{n}(\s*[.:|]|\s+(?-i:[A-Z])|\s*$)",
                             $@"^\s*tab(le)?s?\.?\s*{n}([^0-9a-z]|$)" },
            "cite" => new[] { $@"^\s*(\[\s*{n}\s*\]|{n}\.\s)" },
            // (some publishers' fonts give an equation's brackets as ð and Þ)
            "eq" => new[] { $@"[(ð]\s*{n}\s*[)Þ]\s*$" },
            _ => Array.Empty<string>(),
        };
        var ordered = frags.OrderBy(f => f.Box.Y).ToList();
        foreach (var pattern in tries)
        {
            var rx = new Regex(pattern, Ci);
            foreach (var f in ordered)
                if (rx.IsMatch(f.Text))
                    // an equation from a little above its number's line (a fraction's upper half)
                    return kind == "eq" ? (f.Box.X + 4, Math.Max(0, f.Box.Y - 14)) : (f.Box.X + 4, f.Box.Y);
        }
        return (null, null);
    }

    private sealed class Row
    {
        public ViewRect Box;
        public double FirstX;
        public string FirstText = "";
        public bool Caption => CaptionStart.IsMatch(FirstText);
    }

    /// <summary>The area to show, in view units on the target page, and whether it is a picture (with its caption).</summary>
    /// <param name="graphics">The page's drawn objects: lines and shapes, images, shadings and embedded drawings.</param>
    /// <param name="vx">The link's point, where the file gives it (null: not given).</param>
    public static (ViewRect Area, bool Figure) Region(double pageW, double pageH, IReadOnlyList<Frag> frags, IReadOnlyList<ViewRect> graphics, double? vx, double? vy)
    {
        var text = frags.Where(f => f.Box.Width > 0.3 && f.Box.Height > 0.3).ToList();
        if (text.Count == 0)
        {
            double t0 = Math.Clamp(vy ?? 0, 0, Math.Max(0, pageH - Below));
            return (Finish(ViewRect.FromLTRB(0, t0, pageW, Math.Min(pageH, t0 + Below)), default, text, pageW, pageH), false);
        }
        double y = Math.Clamp(vy ?? text.Min(f => f.Box.Y), 0, pageH);
        double blockW = Math.Max(1, text.Max(f => f.Box.Right) - text.Min(f => f.Box.X));

        var (colL, colR) = Column(text, vx, y);
        var rows = Rows(text, colL, colR);
        // drawn objects in that column: not the page's background, nor a rule across the whole text (a running head's)
        var pics = graphics.Where(b => b.Right > colL - 2 && b.X < colR + 2 && b.Width * b.Height < pageW * pageH * 0.6
                                       && !(b.Height <= 2.5 && b.Width >= 0.85 * blockW)).ToList();

        // the point is on a figure's caption: the picture is above it
        var target = rows.Where(r => r.Box.Bottom > y - 2 && r.Box.Y < y + 40).OrderBy(r => r.Box.Y).FirstOrDefault();
        if (target is { Caption: true })
        {
            double capTop = target.Box.Y, capBottom = CaptionBottom(rows, target);
            var seeds = pics.Where(b => b.Bottom <= capTop + 4 && b.Bottom >= capTop - Reach).ToList();
            if (seeds.Count > 0)
            {
                var fig = Gather(seeds, pics, rows, colR - colL, up: true);
                if (fig.Height >= 20)
                {
                    var whole = ViewRect.FromLTRB(Math.Min(colL, fig.X), fig.Y, Math.Max(colR, fig.Right), capBottom);
                    return (Finish(whole, whole, text, pageW, pageH), true);
                }
            }
            // no drawing found above it (a picture made of text?): twice as much room above as a plain peek has below
            return (Finish(ViewRect.FromLTRB(colL, Math.Max(0, capTop - 2 * Below), colR, capBottom),
                           ViewRect.FromLTRB(colL, capTop, colR, capBottom), text, pageW, pageH), false);
        }

        // a picture starts at the point: all of it, and its caption under it
        double mathBottom = 0;
        var starts = pics.Where(b => b.Y >= y - 6 && b.Y <= y + Reach && b.Bottom > y).ToList();
        if (starts.Count > 0)
        {
            var fig = Gather(starts, pics, rows, colR - colL, up: false);
            // only thin lines, and no two of them alike (as a table's rules are): fraction bars, an equation, shown as
            // one (below), whole
            var parts = pics.Where(b => b.IntersectsWith(fig)).ToList();
            bool table = parts.Where(b => b.Height < 2.5 && b.Width >= 40)
                              .GroupBy(b => (Math.Round(b.X), Math.Round(b.Width))).Any(g => g.Count() >= 2);
            bool math = !table && parts.All(b => b.Height < 2.5);
            if (math) mathBottom = fig.Bottom;
            else if (fig.Height >= 40)
            {
                var cap = rows.Where(r => r.Caption && r.Box.Y >= fig.Bottom - 4 && r.Box.Y <= fig.Bottom + 30).OrderBy(r => r.Box.Y).FirstOrDefault();
                double bottom = cap != null ? CaptionBottom(rows, cap) : fig.Bottom;
                var whole = ViewRect.FromLTRB(Math.Min(colL, fig.X), fig.Y, Math.Max(colR, fig.Right), bottom);
                return (Finish(whole, whole, text, pageW, pageH), true);
            }
        }

        // the point and what follows it (near the foot of the page: the page's last part)
        double top = Math.Clamp(y, 0, Math.Max(0, pageH - Below));
        return (Finish(ViewRect.FromLTRB(colL, top, colR, Math.Min(pageH, Math.Max(top + Below, mathBottom + 24))),
                       ViewRect.FromLTRB(colL, y, colR, Math.Min(pageH, Math.Max(y + 1, mathBottom))), text, pageW, pageH), false);
    }

    /// <summary>The area with a margin, less any text above <paramref name="keep"/> and any line it would cut through at
    /// its other edges (the start of the next one, the next column's text).</summary>
    private static ViewRect Finish(ViewRect show, ViewRect keep, List<Frag> text, double pageW, double pageH)
    {
        double l = Math.Clamp(show.X - SidePad, 0, pageW), r = Math.Clamp(show.Right + SidePad, 0, pageW);
        double t = Math.Clamp(show.Y - Pad, 0, pageH), b = Math.Clamp(show.Bottom + Pad, 0, pageH);
        foreach (var f in text)
        {
            var x = f.Box;
            if (x.Right <= l || x.X >= r || x.Bottom <= t || x.Y >= b) continue;
            if (x.Bottom <= keep.Y + 1) t = Math.Max(t, x.Bottom + 0.5);   // (it starts at what it points to)
            if (x.Bottom > b && x.Y >= keep.Bottom - 1) b = Math.Min(b, x.Y - 0.5);
            if (x.X < l && x.Right <= keep.X + 1) l = Math.Max(l, x.Right + 0.5);
            if (x.Right > r && x.X >= keep.Right - 1) r = Math.Min(r, x.X - 0.5);
        }
        if (r - l < 20) { l = Math.Clamp(show.X - SidePad, 0, pageW); r = Math.Clamp(show.Right + SidePad, 0, pageW); }
        if (b - t < 12) { t = Math.Clamp(show.Y - Pad, 0, pageH); b = Math.Clamp(show.Bottom + Pad, 0, pageH); }
        return ViewRect.FromLTRB(l, t, r, Math.Max(b, t + 1));
    }

    private static double HDist(ViewRect b, double x) => x < b.X ? b.X - x : x > b.Right ? x - b.Right : 0;

    /// <summary>The text column around the point: the lines near it that the point is in (or nearest to), and every
    /// line that overlaps them sideways; in a two-column paper, the other column doesn't.</summary>
    private static (double L, double R) Column(List<Frag> text, double? vx, double y)
    {
        var near = text.Where(f => f.Box.Bottom > y - 80 && f.Box.Y < y + 300).ToList();
        if (near.Count == 0) near = text;
        List<Frag> seed;
        var wide = near.Where(f => f.Box.Width >= 20).ToList();   // (not a page number, an equation number, a mark)
        if (wide.Count > 0) near = wide;
        if (vx is double x)
        {
            seed = near.Where(f => f.Box.X - 4 <= x && x <= f.Box.Right + 4).ToList();
            if (seed.Count == 0)
            {
                double best = near.Min(f => HDist(f.Box, x));
                seed = near.Where(f => HDist(f.Box, x) <= best + 1).ToList();
            }
        }
        else
        {
            double top = near.Where(f => f.Box.Bottom >= y).Select(f => f.Box.Y).DefaultIfEmpty(near.Min(f => f.Box.Y)).Min();
            seed = near.Where(f => Math.Abs(f.Box.Y - top) < 6).ToList();
            if (seed.Count == 0) seed = near;
        }
        double l = seed.Min(f => f.Box.X), r = seed.Max(f => f.Box.Right);
        for (int pass = 0; pass < 6; pass++)
        {
            bool grew = false;
            foreach (var f in near)
                if (f.Box.Right > l + 1 && f.Box.X < r - 1 && (f.Box.X < l - 0.5 || f.Box.Right > r + 0.5))
                {
                    l = Math.Min(l, f.Box.X);
                    r = Math.Max(r, f.Box.Right);
                    grew = true;
                }
            if (!grew) break;
        }
        return (l, r);
    }

    /// <summary>The column's text as whole lines, top to bottom.</summary>
    private static List<Row> Rows(List<Frag> text, double colL, double colR)
    {
        var rows = new List<Row>();
        foreach (var f in text.Where(f => f.Box.Right > colL - 1 && f.Box.X < colR + 1).OrderBy(f => f.Box.Y))
        {
            Row? hit = null;
            for (int i = rows.Count - 1; i >= 0 && i >= rows.Count - 8; i--)
            {
                var r = rows[i].Box;
                double ov = Math.Min(r.Bottom, f.Box.Bottom) - Math.Max(r.Y, f.Box.Y);
                if (ov > Math.Min(r.Height, f.Box.Height) * 0.5) { hit = rows[i]; break; }
            }
            if (hit == null) rows.Add(new Row { Box = f.Box, FirstX = f.Box.X, FirstText = f.Text });
            else
            {
                hit.Box = hit.Box.Union(f.Box);
                if (f.Box.X < hit.FirstX) { hit.FirstX = f.Box.X; hit.FirstText = f.Text; }
            }
        }
        rows.Sort((a, b) => a.Box.Y.CompareTo(b.Box.Y));
        return rows;
    }

    /// <summary>Where a caption that starts at <paramref name="cap"/> ends: its next lines follow as closely as the
    /// column's lines usually do.</summary>
    private static double CaptionBottom(List<Row> rows, Row cap)
    {
        var gaps = new List<double>();
        for (int i = 1; i < rows.Count; i++)
        {
            double g = rows[i].Box.Y - rows[i - 1].Box.Bottom;
            if (g > -1 && g < 40) gaps.Add(g);
        }
        gaps.Sort();
        double leading = gaps.Count > 0 ? gaps[gaps.Count / 2] : 3;
        double bottom = cap.Box.Bottom;
        int count = 0;
        foreach (var r in rows.Where(r => r.Box.Y > cap.Box.Y + 1))
        {
            if (r.Box.Y - bottom > Math.Max(2.5, leading * 1.3 + 1) || ++count > 10 || r.Caption) break;
            bottom = Math.Max(bottom, r.Box.Bottom);
        }
        return bottom;
    }

    /// <summary>The picture <paramref name="seeds"/> belong to: its drawn parts and its labels, gathered upwards (from a
    /// caption) or downwards (from the point) until neither brings in more.</summary>
    private static ViewRect Gather(List<ViewRect> seeds, List<ViewRect> pics, List<Row> rows, double colW, bool up)
    {
        var box = seeds[0];
        foreach (var s in seeds) box = box.Union(s);
        var order = up ? pics.OrderByDescending(b => b.Bottom).ToList() : pics.OrderBy(b => b.Y).ToList();
        for (int i = 0; i < 6; i++)
        {
            var next = WithLabels(Grow(box, order, up), rows, colW);
            if (next == box) break;
            box = next;
        }
        return box;
    }

    /// <summary>Every drawn object that touches <paramref name="box"/> or is within a small gap of it, in one sweep
    /// (<paramref name="order"/> is sorted in the direction of growth).</summary>
    private static ViewRect Grow(ViewRect box, List<ViewRect> order, bool up)
    {
        foreach (var b in order)
        {
            bool joins = up ? b.Bottom >= box.Y - Gap && b.Y <= box.Bottom + 2
                            : b.Y <= box.Bottom + Gap && b.Bottom >= box.Y - 2;
            if (joins) box = box.Union(b);
        }
        return box;
    }

    /// <summary>The picture with the text that is part of it: text inside it, and short text right beside it.</summary>
    private static ViewRect WithLabels(ViewRect fig, List<Row> rows, double colW)
    {
        var box = fig;
        foreach (var r in rows)
        {
            if (r.Caption) continue;
            var b = r.Box;
            bool inside = b.Bottom > fig.Y + 1 && b.Y < fig.Bottom - 1;
            bool beside = b.Bottom >= fig.Y - LabelReach && b.Y <= fig.Bottom + LabelReach && b.Width < colW * 0.6;
            if (inside || beside) box = box.Union(b);
        }
        return box;
    }
}
