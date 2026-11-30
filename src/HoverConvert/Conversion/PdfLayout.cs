using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics.Colors;

namespace HoverConvert.Conversion;

// Coordinates here are points from the page's top-left corner, y pointing down.

internal readonly record struct Box(double X0, double Y0, double X1, double Y1)
{
    public double W => X1 - X0;
    public double H => Y1 - Y0;
    public double Cx => (X0 + X1) / 2;
    public double Cy => (Y0 + Y1) / 2;
    public bool Contains(double x, double y) => x >= X0 && x <= X1 && y >= Y0 && y <= Y1;
    public bool Contains(Box b, double tol) => b.X0 >= X0 - tol && b.X1 <= X1 + tol && b.Y0 >= Y0 - tol && b.Y1 <= Y1 + tol;
    public bool Touches(Box b, double tol = 0) => b.X0 <= X1 + tol && b.X1 >= X0 - tol && b.Y0 <= Y1 + tol && b.Y1 >= Y0 - tol;
    public Box Union(Box b) => new(Math.Min(X0, b.X0), Math.Min(Y0, b.Y0), Math.Max(X1, b.X1), Math.Max(Y1, b.Y1));
    public Box Clip(Box to) => new(Math.Max(X0, to.X0), Math.Max(Y0, to.Y0), Math.Min(X1, to.X1), Math.Min(Y1, to.Y1));
    public Box Grow(double d) => new(X0 - d, Y0 - d, X1 + d, Y1 + d);
}

internal sealed record RunStyle(string Font, double Size, bool Bold, bool Italic, string Color, bool Underline = false, int VertAlign = 0, string? Link = null);

internal sealed record Glyph(string Text, Box Box, double Baseline, RunStyle Style)
{
    public bool IsSpace => string.IsNullOrWhiteSpace(Text);
}

/// <summary>Text in one style. Spacing (points per character) makes the substitute font as wide as the PDF's.</summary>
internal sealed record Run(string Text, RunStyle Style, bool Rtl = false, double Spacing = 0);

/// <summary>A stretch of text on one line without a wide gap in it.</summary>
internal sealed class Segment
{
    public List<Glyph> Glyphs = [];
    public double X0, X1, Baseline, Size;
    public bool Rtl;
    public string Text => string.Concat(Glyphs.Select(g => g.Text));
    public RunStyle Main => Glyphs.Where(g => !g.IsSpace).GroupBy(g => g.Style).MaxBy(g => g.Count())!.Key;

    public double FirstWordWidth()
    {
        var word = (Rtl ? Glyphs.AsEnumerable().Reverse() : Glyphs).TakeWhile(g => !g.IsSpace).ToList();
        return word.Count == 0 ? 0 : word.Max(g => g.Box.X1) - word.Min(g => g.Box.X0);
    }
}

internal abstract class Block
{
    public double Top, Bottom;
}

internal sealed class ParaBlock : Block
{
    public double Left, Right, First, Pitch;      // absolute x positions (mirrored for right-to-left); distance between baselines
    public string Align = "left";
    public bool Rtl;
    public List<double> Tabs = [];
    public double? LeaderTab;                     // right tab filled with dots, as in a table of contents
    public List<Run> Runs = [];                   // "\t" is a tab
    public int Lines = 1;
}

internal sealed class TableBlock : Block
{
    public double[] Xs = [], Ys = [];
    public List<Cell> Cells = [];
    public Box Area => new(Xs[0], Ys[0], Xs[^1], Ys[^1]);
    public sealed record Cell(int Row, int Col, int RowSpan, int ColSpan, Box Box, string? Fill,
                              string? BTop, string? BLeft, string? BBottom, string? BRight, List<Block> Content, int Turn);   // Turn: 1 reads upwards, -1 downwards
}

internal sealed class ColumnsBlock : Block
{
    public List<(Box Area, List<Block> Content)> Columns = [];
}

/// <summary>A letter of slanted text, such as a watermark. The angle is in degrees, clockwise.</summary>
internal sealed record SlantedLetter(string Text, double X, double Y, double Angle, double Width, RunStyle Style, Box Box);

internal sealed record Shape(Box Box, string? Fill, string? Stroke = null, double StrokeWidth = 0, bool Round = false);

/// <summary>Without data, the region is taken from the rendered page.</summary>
internal sealed record PagePicture(Box Box, byte[]? Data);

internal sealed class PageLayout
{
    public double Width, Height;
    public Box Content;
    public List<Block> Blocks = [];
    public List<PagePicture> Pictures = [];
    public List<Shape> Shapes = [];
    public List<SlantedLetter> Watermark = [];
    public List<(Box Box, string Path, string Color)> Backdrop = [];   // drawings with text on top, as SVG paths
    public bool HasText;
}

/// <summary>Works out paragraphs, columns, lists and ruled tables from the positions of letters and lines on a PDF page.</summary>
internal sealed class PdfLayout
{
    private sealed record Rule(bool Horizontal, double Pos, double From, double To, double Width, string Color)
    {
        public Box Box => Horizontal ? new(From, Pos, To, Pos) : new(Pos, From, Pos, To);
    }

    private readonly Page _page;
    private readonly FontMatcher _fonts;
    private readonly double _h;
    private readonly Box _area;
    private readonly List<Rule> _rules = [];
    private readonly List<Shape> _fills = [];
    private readonly List<Box> _drawings = [];
    private readonly List<(Box Box, string Path, string Color)> _filled = [];
    private readonly List<(Glyph Glyph, int Turn)> _turned = [];
    private readonly List<SlantedLetter> _slanted = [];
    private readonly List<Box> _charts = [];
    private readonly List<Shape> _rounded = [];
    private List<Glyph> _glyphs = [];

    private PdfLayout(Page page, FontMatcher fonts) =>
        (_page, _fonts, _h, _area) = (page, fonts, page.Height, new Box(0, 0, page.Width, page.Height));

    public static PageLayout Analyze(Page page, FontMatcher fonts) => new PdfLayout(page, fonts).Run();

    private Box Flip(PdfRectangle r)
    {
        double[] xs = [r.TopLeft.X, r.TopRight.X, r.BottomLeft.X, r.BottomRight.X];
        double[] ys = [r.TopLeft.Y, r.TopRight.Y, r.BottomLeft.Y, r.BottomRight.Y];
        return new(xs.Min(), _h - ys.Max(), xs.Max(), _h - ys.Min());
    }

    private (double X, double Y) Flip(PdfPoint p) => (p.X, _h - p.Y);

    private PageLayout Run()
    {
        var layout = new PageLayout { Width = _page.Width, Height = _page.Height, Content = _area };
        ReadGlyphs();
        ReadPaths();
        layout.HasText = _glyphs.Any(g => !g.IsSpace);

        // A full-page scan behind recognized text would only hide that text.
        bool hiddenText = _page.Letters.Any(l => l.RenderingMode == TextRenderingMode.Neither && !string.IsNullOrWhiteSpace(l.Value));
        foreach (var img in _page.GetImages())
        {
            var b = Flip(img.BoundingBox);
            if (b.W < 1 || b.H < 1 || !b.Touches(_area)) continue;
            if (hiddenText && layout.HasText && b.W * b.H > 0.6 * _area.W * _area.H) continue;
            if (ReadPicture(img, b) is { } p) layout.Pictures.Add(p);
        }
        foreach (var d in Cluster(_drawings, 3).Where(d => d.W > 2 || d.H > 2))
        {
            // Labels of a chart belong to its picture. Text that only runs across the drawing must stay editable.
            var inside = _glyphs.Where(g => !g.IsSpace && d.Contains(g.Box.Cx, g.Box.Cy)).ToList();
            bool crossed = inside.Any(g => _glyphs.Any(o => !o.IsSpace && !d.Contains(o.Box.Cx, o.Box.Cy) && Math.Abs(o.Baseline - g.Baseline) < 1
                && Math.Max(o.Box.X0 - g.Box.X1, g.Box.X0 - o.Box.X1) < 0.5 * g.Style.Size));
            if (crossed || inside.Count > 250) layout.Backdrop.AddRange(_filled.Where(f => d.Contains(f.Box, 1)));
            else layout.Pictures.Add(new PagePicture(d.Grow(1).Clip(_area), null));
        }
        // A watermark across the text can't be cut out of the page without the text.
        if (_slanted.Any(s => _glyphs.Any(g => !g.IsSpace && g.Box.Touches(s.Box)))) layout.Watermark = _slanted;
        else layout.Pictures.AddRange(Cluster(_slanted.Select(s => s.Box).ToList(), 3).Select(d => new PagePicture(d.Grow(1).Clip(_area), null)));

        var regions = layout.Pictures.Where(p => p.Data == null).Select(p => p.Box).ToList();
        _glyphs.RemoveAll(g => regions.Any(r => r.Contains(g.Box.Cx, g.Box.Cy)));
        _rules.RemoveAll(r => regions.Any(b => b.Contains(r.Box, 1)));
        _fills.RemoveAll(f => regions.Any(b => b.Contains(f.Box, 1)));
        _rounded.RemoveAll(f => regions.Any(b => b.Contains(f.Box, 1)));
        _turned.RemoveAll(t => regions.Any(r => r.Contains(t.Glyph.Box.Cx, t.Glyph.Box.Cy)));

        Underline();
        // Tables take their letters first, so text never runs across a cell border.
        var blocks = FindTables().Cast<Block>().ToList();
        layout.Pictures.RemoveAll(p => p.Data == null && _charts.Any(c => c.Contains(p.Box, 2)));
        layout.Pictures.AddRange(_charts.Select(c => new PagePicture(c.Grow(1).Clip(_area), null)));
        var segs = BuildSegments(_glyphs);
        var tables = blocks.Cast<TableBlock>().ToList();
        if (segs.Count + tables.Count > 0)
        {
            double x0 = segs.Select(s => s.X0).Concat(tables.Select(t => t.Xs[0])).Min();
            double x1 = segs.Select(s => s.X1).Concat(tables.Select(t => t.Xs[^1])).Max();
            blocks.AddRange(BuildBlocks(segs, x0, x1, tables));
            layout.Blocks = blocks.OrderBy(b => b.Top).ToList();
            layout.Content = new Box(x0, blocks.Min(b => b.Top), x1, blocks.Max(b => b.Bottom));
        }

        layout.Shapes.AddRange(_fills.Where(f => f.Box.W * f.Box.H < 0.5 * _area.W * _area.H || f.Fill != "FFFFFF"));
        layout.Shapes.AddRange(_rounded);
        // Turned text outside a table.
        layout.Pictures.AddRange(Cluster(_turned.Select(t => t.Glyph.Box).ToList(), 4)
            .Where(d => !_glyphs.Any(g => !g.IsSpace && d.Contains(g.Box.Cx, g.Box.Cy))).Select(d => new PagePicture(d.Grow(1).Clip(_area), null)));
        layout.Shapes.AddRange(_rules.Select(r => new Shape(r.Horizontal
            ? new Box(r.From, r.Pos - r.Width / 2, r.To, r.Pos + r.Width / 2)
            : new Box(r.Pos - r.Width / 2, r.From, r.Pos + r.Width / 2, r.To), r.Color)));
        if (layout.Shapes.Count > 400) layout.Shapes.RemoveRange(400, layout.Shapes.Count - 400);
        return layout;
    }

    private static List<Box> Cluster(List<Box> boxes, double tol)
    {
        var result = new List<Box>();
        foreach (var start in boxes)
        {
            var b = start;
            for (int i = 0; i < result.Count; i++)
                if (result[i].Touches(b, tol)) { b = b.Union(result[i]); result.RemoveAt(i); i = -1; }
            result.Add(b);
        }
        return result;
    }

    // ---------------- reading ----------------

    private static string Hex(IColor? color)
    {
        try
        {
            if (color == null) return "000000";
            var (r, g, b) = color.ToRGBValues();
            static int C(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
            return $"{C((double)r):X2}{C((double)g):X2}{C((double)b):X2}";
        }
        catch { return "000000"; }   // patterns have no single color
    }

    private void ReadGlyphs()
    {
        var links = new List<(Box Box, string Uri)>();
        try { links = _page.GetHyperlinks().Where(l => Uri.TryCreate(l.Uri, UriKind.Absolute, out _)).Select(l => (Flip(l.Bounds), l.Uri)).ToList(); }
        catch { }

        var seen = new HashSet<(string, int, int)>();
        foreach (var l in _page.Letters)
        {
            string text = Normalize(l.Value ?? "");
            if (text.Length == 0) continue;
            if (l.TextOrientation != TextOrientation.Horizontal)
            {
                // Turned text can stand in table cells. Other slanted text can't be part of a paragraph.
                int turn = l.EndBaseLine.Y > l.StartBaseLine.Y ? 1 : -1;
                if (l.TextOrientation is not (TextOrientation.Rotate90 or TextOrientation.Rotate270))
                {
                    if (!string.IsNullOrWhiteSpace(text)) AddSlanted(l, text);
                    continue;
                }
                double em = l.PointSize is >= 1 and <= 400 ? l.PointSize : 10, bx = l.StartBaseLine.X;
                double y0 = _h - Math.Max(l.StartBaseLine.Y, l.EndBaseLine.Y), y1 = _h - Math.Min(l.StartBaseLine.Y, l.EndBaseLine.Y);
                var turnedBox = turn > 0 ? new Box(bx - 0.75 * em, y0, bx + 0.2 * em, y1) : new Box(bx - 0.2 * em, y0, bx + 0.75 * em, y1);
                var (tf, tb, ti) = _fonts.Match(l.FontName, l.FontDetails.IsBold, l.FontDetails.IsItalic);
                _turned.Add((new Glyph(text, turnedBox, bx, new RunStyle(tf, Math.Round(em * 2) / 2, tb, ti, Hex(l.FillColor))), turn));
                continue;
            }
            double baseline = _h - l.StartBaseLine.Y;
            double x0 = Math.Min(l.StartBaseLine.X, l.EndBaseLine.X), x1 = Math.Max(l.StartBaseLine.X, l.EndBaseLine.X);
            double size = l.PointSize is >= 1 and <= 400 ? l.PointSize : Math.Clamp(l.BoundingBox.Height, 4, 100);
            var box = new Box(x0, baseline - 0.75 * size, x1, baseline + 0.2 * size);
            if (!_area.Contains(box.Cx, box.Cy)) continue;
            // Fake bold draws the same letter twice, slightly shifted.
            if (!string.IsNullOrWhiteSpace(text) && !seen.Add((text, (int)Math.Round(x0 / 0.7), (int)Math.Round(baseline / 0.7)))) continue;

            var (font, bold, italic) = _fonts.Match(l.FontName, l.FontDetails.IsBold, l.FontDetails.IsItalic);
            string? link = links.FirstOrDefault(k => k.Box.Contains(box.Cx, box.Cy)).Uri;
            string color = l.RenderingMode == TextRenderingMode.Neither ? "000000" : Hex(l.FillColor);
            _glyphs.Add(new Glyph(text, box, baseline, new RunStyle(font, Math.Round(size * 2) / 2, bold, italic, color, false, 0, link)));
        }
    }

    private void AddSlanted(Letter l, string text)
    {
        var ((x, y), (ex, ey)) = (Flip(l.StartBaseLine), Flip(l.EndBaseLine));
        var (font, bold, italic) = _fonts.Match(l.FontName, l.FontDetails.IsBold, l.FontDetails.IsItalic);
        double size = l.PointSize is >= 1 and <= 1000 ? l.PointSize : 10;
        double angle = Math.Atan2(ey - y, ex - x), up = 0.8 * size, down = 0.22 * size, sin = Math.Sin(angle), cos = Math.Cos(angle);
        // The corners of the letter: its baseline, moved up and down at a right angle.
        double[] xs = [x + up * sin, x - down * sin, ex + up * sin, ex - down * sin], ys = [y - up * cos, y + down * cos, ey - up * cos, ey + down * cos];
        _slanted.Add(new SlantedLetter(text, x, y, angle * 180 / Math.PI, Math.Sqrt((ex - x) * (ex - x) + (ey - y) * (ey - y)),
            new RunStyle(font, size, bold, italic, Hex(l.FillColor)), new Box(xs.Min(), ys.Min(), xs.Max(), ys.Max())));
    }

    private static string Normalize(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (c is '' or '' or '' or '') sb.Append('•');   // bullets of the Symbol and Wingdings fonts
            else if (c is ' ' or '\t') sb.Append(' ');
            else if (c is >= 'ﬀ' and <= 'ﬆ' or >= 'ﭐ' and <= '﷿' or >= 'ﹰ' and <= 'ﻼ')
                sb.Append(c.ToString().Normalize(NormalizationForm.FormKC));               // ligatures and Arabic presentation forms
            else if (c >= ' ' && c is not ('￾' or '￿')) sb.Append(c);
        }
        return sb.ToString();
    }

    private PagePicture? ReadPicture(IPdfImage img, Box box)
    {
        bool textOnTop = _glyphs.Any(g => !g.IsSpace && box.Contains(g.Box.Cx, g.Box.Cy));
        bool masked = img.MaskImage != null || img.IsImageMask;
        // Without text on top, the rendered page is the most faithful source.
        var fromPage = new PagePicture(box.Clip(_area), null);
        if (!textOnTop && (masked || Math.Abs(img.BoundingBox.Rotation) > 0.5)) return fromPage;
        try
        {
            byte[] raw = img.RawBytes.ToArray();
            if (!masked && raw.Length > 3 && raw[0] == 0xFF && raw[1] == 0xD8 && img.ColorSpaceDetails?.NumberOfColorComponents is 1 or 3)
            {
                using var codec = SkiaSharp.SKCodec.Create(new MemoryStream(raw));
                if (codec != null) return new PagePicture(box, raw);
            }
            if (img.TryGetPng(out var png)) return new PagePicture(box, png);
        }
        catch { }
        return textOnTop ? null : fromPage;
    }

    private void ReadPaths()
    {
        foreach (var path in _page.Paths)
        {
            if (path.IsClipping || !(path.IsFilled || path.IsStroked)) continue;
            string fill = Hex(path.FillColor), stroke = Hex(path.StrokeColor);
            // The width doesn't include the scale of the drawing, so a huge one can't be right.
            double lw = path.LineWidth > 4 ? 0.75 : Math.Max((double)path.LineWidth, 0.25);
            foreach (var sub in path)
            {
                if (sub.GetBoundingRectangle() is not { } bounds) continue;
                var b = Flip(bounds);
                if (!b.Touches(_area)) continue;
                var lines = sub.Commands.OfType<PdfSubpath.Line>().ToList();
                bool curved = sub.Commands.Any(c => c is PdfSubpath.BezierCurve);
                bool axis = !curved && lines.All(l => Math.Abs(l.From.X - l.To.X) < 0.7 || Math.Abs(l.From.Y - l.To.Y) < 0.7);
                if (!axis)
                {
                    // A rounded box behind text.
                    if (curved && lines.Count >= 2 && lines.All(l => Math.Abs(l.From.X - l.To.X) < 0.7 || Math.Abs(l.From.Y - l.To.Y) < 0.7)
                        && lines.Max(l => l.Length) > 0.4 * Math.Max(b.W, b.H) && _glyphs.Any(g => !g.IsSpace && b.Contains(g.Box.Cx, g.Box.Cy)))
                    {
                        _rounded.Add(new Shape(b, path.IsFilled ? fill : null, path.IsStroked ? stroke : null, lw, true));
                        continue;
                    }
                    if (path.IsFilled && fill != "FFFFFF") _filled.Add((b.Clip(_area), SvgPath(sub), fill));
                    if ((path.IsStroked || fill != "FFFFFF") && b.W * b.H < 0.9 * _area.W * _area.H) _drawings.Add(b.Clip(_area));
                    continue;
                }
                bool rect = sub.IsDrawnAsRectangle || lines.Count is >= 3 and <= 5 && b.W > 0.1 && b.H > 0.1
                            && lines.All(l => OnEdge(Flip(l.From), b) && OnEdge(Flip(l.To), b));
                if (path.IsFilled)
                {
                    if (b.H <= 3 || b.W <= 3)
                    {
                        if (fill != "FFFFFF" && Math.Max(b.W, b.H) > 1.5)
                            _rules.Add(b.W >= b.H ? new Rule(true, b.Cy, b.X0, b.X1, Math.Max(b.H, 0.25), fill)
                                                  : new Rule(false, b.Cx, b.Y0, b.Y1, Math.Max(b.W, 0.25), fill));
                        continue;
                    }
                    if (rect) _fills.Add(new Shape(b.Clip(_area), fill));
                    else if (fill != "FFFFFF") _drawings.Add(b.Clip(_area));
                }
                if (!path.IsStroked || stroke == "FFFFFF") continue;
                if (rect)
                {
                    _rules.Add(new Rule(true, b.Y0, b.X0, b.X1, lw, stroke));
                    _rules.Add(new Rule(true, b.Y1, b.X0, b.X1, lw, stroke));
                    _rules.Add(new Rule(false, b.X0, b.Y0, b.Y1, lw, stroke));
                    _rules.Add(new Rule(false, b.X1, b.Y0, b.Y1, lw, stroke));
                }
                else
                    foreach (var l in lines)
                    {
                        var (p, q) = (Flip(l.From), Flip(l.To));
                        if (Math.Abs(p.Y - q.Y) < 0.7) _rules.Add(new Rule(true, p.Y, Math.Min(p.X, q.X), Math.Max(p.X, q.X), lw, stroke));
                        else _rules.Add(new Rule(false, p.X, Math.Min(p.Y, q.Y), Math.Max(p.Y, q.Y), lw, stroke));
                    }
            }
        }
        _rules.RemoveAll(r => r.To - r.From < 1.5);
        if (_rules.Count > 6000) _rules.Clear();
    }

    private string SvgPath(PdfSubpath sub)
    {
        var sb = new StringBuilder();
        string P(PdfPoint p) => FormattableString.Invariant($"{p.X:0.###} {_h - p.Y:0.###} ");
        foreach (var c in sub.Commands)
            sb.Append(c switch
            {
                PdfSubpath.Move m => "M " + P(m.Location),
                PdfSubpath.Line l => "L " + P(l.To),
                PdfSubpath.CubicBezierCurve b => "C " + P(b.FirstControlPoint) + P(b.SecondControlPoint) + P(b.EndPoint),
                PdfSubpath.Close => "Z ",
                _ => "",
            });
        return sb.ToString();
    }

    private static bool OnEdge((double X, double Y) p, Box b) =>
        Math.Abs(p.X - b.X0) < 0.7 || Math.Abs(p.X - b.X1) < 0.7 || Math.Abs(p.Y - b.Y0) < 0.7 || Math.Abs(p.Y - b.Y1) < 0.7;

    private void Underline()
    {
        foreach (var r in _rules.Where(r => r.Horizontal && r.Width < 2).ToList())
        {
            // Part of a table's border.
            if (_rules.Any(o => !o.Horizontal && o.Box.Touches(r.Box, 1.5))) continue;
            var above = Enumerable.Range(0, _glyphs.Count).Where(i =>
            {
                var g = _glyphs[i];
                return g.Box.Cx > r.From - 0.5 && g.Box.Cx < r.To + 0.5
                       && r.Pos - g.Baseline > 0.3 && r.Pos - g.Baseline < 0.24 * g.Style.Size;
            }).ToList();
            var ink = above.Where(i => !_glyphs[i].IsSpace).ToList();
            if (ink.Count == 0) continue;
            // An underline is as long as its text. A longer line is a border or a separator.
            if (Math.Abs(ink.Min(i => _glyphs[i].Box.X0) - r.From) > 4 || Math.Abs(ink.Max(i => _glyphs[i].Box.X1) - r.To) > 4) continue;
            foreach (int i in above) _glyphs[i] = _glyphs[i] with { Style = _glyphs[i].Style with { Underline = true } };
            _rules.Remove(r);
        }
    }

    // ---------------- tables ----------------

    private List<TableBlock> FindTables()
    {
        var tables = new List<TableBlock>();
        var pending = new List<Rule>(_rules);
        var groups = new List<(List<Rule> Rules, Box Box)>();
        while (pending.Count > 0)
        {
            var group = new List<Rule> { pending[^1] };
            pending.RemoveAt(pending.Count - 1);
            for (int i = 0; i < group.Count; i++)
                for (int j = pending.Count - 1; j >= 0; j--)
                    if (pending[j].Box.Touches(group[i].Box, 2)) { group.Add(pending[j]); pending.RemoveAt(j); }
            groups.Add((group, group.Select(r => r.Box).Aggregate((a, b) => a.Union(b))));
        }

        foreach (var (group, _) in groups.OrderBy(g => g.Box.W * g.Box.H))
        {
            double[] xs = Positions(group.Where(r => !r.Horizontal).Select(r => r.Pos));
            double[] ys = Positions(group.Where(r => r.Horizontal).Select(r => r.Pos));
            if (xs.Length is < 2 or > 60 || ys.Length is < 2 or > 300) continue;
            var area = new Box(xs[0], ys[0], xs[^1], ys[^1]);
            // One big frame around everything is a page border.
            if (xs.Length == 2 && ys.Length == 2 && (area.W * area.H > 0.6 * _area.W * _area.H
                || groups.Any(g => g.Rules != group && g.Rules.Count > 3 && area.Contains(g.Box, 1)))) continue;
            if (tables.Any(t => t.Area.Touches(area, -3))) continue;
            if (!_glyphs.Concat(_turned.Select(t => t.Glyph)).Any(g => !g.IsSpace && area.Contains(g.Box.Cx, g.Box.Cy))) continue;
            // Filled shapes that don't follow the grid are the bars of a chart. A chart is one picture.
            bool OnGrid(Box b) => xs.Any(x => Math.Abs(x - b.X0) < 4) && ys.Any(y => Math.Abs(y - b.Y0) < 4);
            if (xs.Length == 2 && ys.Length == 2 && _fills.Count(f => f.Fill != "FFFFFF" && area.Contains(f.Box, 0) && !OnGrid(f.Box)
                    && !_glyphs.Any(g => !g.IsSpace && f.Box.Contains(g.Box.Cx, g.Box.Cy))) >= 3
                || _drawings.Count(d => area.Contains(d, 1)) is >= 5 and var parts && _glyphs.Count(g => !g.IsSpace && area.Contains(g.Box.Cx, g.Box.Cy)) < 10 * parts)
            {
                _charts.Add(area);
                _glyphs.RemoveAll(g => area.Contains(g.Box.Cx, g.Box.Cy));
                _rules.RemoveAll(r => area.Contains(r.Box, 3));
                _fills.RemoveAll(f => area.Contains(f.Box, 3));
                _turned.RemoveAll(t => area.Contains(t.Glyph.Box.Cx, t.Glyph.Box.Cy));
                continue;
            }
            // Word can't put a table beside other text.
            if (Beside(area)) continue;

            if (_charts.Any(c => c.Touches(area, -3))) continue;
            tables.Add(BuildTable(xs, ys, group));
            foreach (var r in group) _rules.Remove(r);
            _fills.RemoveAll(f => area.Contains(f.Box, 3));
        }

        // A grid of shaded cells, with or without lines between them.
        var shaded = _fills.Where(f => f.Box.H >= 6 && f.Box.W >= 6 && f.Box.W * f.Box.H < 0.5 * _area.W * _area.H
            && !tables.Any(t => t.Area.Touches(f.Box, -2))).ToList();
        foreach (var area in Cluster(shaded.Select(f => f.Box).ToList(), 2))
        {
            var cells = shaded.Where(f => area.Contains(f.Box, 0.1)).ToList();
            if (cells.Count < 4 || cells.Sum(f => f.Box.W * f.Box.H) < 0.85 * area.W * area.H) continue;
            // A cell may be painted in strips.
            for (int i = 0; i < cells.Count; i++)
                for (int j = cells.Count - 1; j > i; j--)
                {
                    Box a = cells[i].Box, b = cells[j].Box;
                    if (cells[i].Fill != cells[j].Fill || Math.Abs(a.X0 - b.X0) > 1 || Math.Abs(a.X1 - b.X1) > 1) continue;
                    if (Math.Min(Math.Abs(a.Y1 - b.Y0), Math.Abs(b.Y1 - a.Y0)) > 0.3 && !a.Contains(b, 0.3) && !b.Contains(a, 0.3)) continue;
                    cells[i] = cells[i] with { Box = a.Union(b) };
                    cells.RemoveAt(j);
                    j = cells.Count;
                }
            var rules = _rules.Where(r => area.Contains(r.Box, 2)).ToList();
            foreach (var f in cells)
                rules.AddRange([new Rule(true, f.Box.Y0, f.Box.X0, f.Box.X1, 0.25, "FFFFFF"), new Rule(true, f.Box.Y1, f.Box.X0, f.Box.X1, 0.25, "FFFFFF"),
                                new Rule(false, f.Box.X0, f.Box.Y0, f.Box.Y1, 0.25, "FFFFFF"), new Rule(false, f.Box.X1, f.Box.Y0, f.Box.Y1, 0.25, "FFFFFF")]);
            double[] xs = Positions(cells.SelectMany(f => new[] { f.Box.X0, f.Box.X1 })), ys = Positions(cells.SelectMany(f => new[] { f.Box.Y0, f.Box.Y1 }));
            if (xs.Length is < 3 or > 60 || ys.Length is < 2 or > 300 || Beside(area)) continue;
            if (cells.Count(f => _glyphs.Any(g => !g.IsSpace && f.Box.Contains(g.Box.Cx, g.Box.Cy))) < 0.4 * cells.Count) continue;
            tables.Add(BuildTable(xs, ys, rules));
            _rules.RemoveAll(r => area.Contains(r.Box, 2));
            _fills.RemoveAll(f => area.Contains(f.Box, 1));
        }

        // Shaded boxes without borders.
        foreach (var f in _fills.OrderBy(f => f.Box.W * f.Box.H).ToList())
        {
            var b = f.Box;
            if (b.W * b.H > 0.5 * _area.W * _area.H || b.H < 8 || f.Fill == "FFFFFF") continue;
            if (!_glyphs.Any(g => !g.IsSpace && b.Contains(g.Box.Cx, g.Box.Cy))) continue;
            if (_fills.Any(o => o != f && o.Box.Touches(b, -2)) || tables.Any(t => t.Area.Touches(b, -2)) || Beside(b)) continue;
            tables.Add(BuildTable([b.X0, b.X1], [b.Y0, b.Y1], []));
            _fills.Remove(f);
        }
        return tables;
    }

    private bool Beside(Box b) => _glyphs.Any(g => !g.IsSpace && !b.Contains(g.Box.Cx, g.Box.Cy) && g.Box.Cy > b.Y0 && g.Box.Cy < b.Y1);

    private static double[] Positions(IEnumerable<double> values)
    {
        var result = new List<List<double>>();
        foreach (double v in values.Order())
            if (result.Count > 0 && v - result[^1][^1] < 2.5) result[^1].Add(v); else result.Add([v]);
        return result.Select(l => l.Average()).ToArray();
    }

    private TableBlock BuildTable(double[] xs, double[] ys, List<Rule> rules)
    {
        int rows = ys.Length - 1, cols = xs.Length - 1;
        // A border may be drawn in pieces.
        Rule? Edge(bool horizontal, double pos, double from, double to)
        {
            var parts = rules.Where(l => l.Horizontal == horizontal && Math.Abs(l.Pos - pos) < 3 && l.To > from && l.From < to).ToList();
            return parts.Sum(l => Math.Min(l.To, to) - Math.Max(l.From, from)) > 0.4 * (to - from) ? parts[0] : null;
        }
        Rule? V(int c, int r0, int r1) => Edge(false, xs[c], ys[r0], ys[r1]);
        Rule? H(int r, int c0, int c1) => Edge(true, ys[r], xs[c0], xs[c1]);
        static string? Border(Rule? r) => r == null ? null : $"{Math.Clamp((int)Math.Round(r.Width * 8), 2, 48)}:{r.Color}";

        var table = new TableBlock { Xs = xs, Ys = ys, Top = ys[0], Bottom = ys[^1] };
        var taken = new bool[rows, cols];
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < cols; c++)
        {
            if (taken[r, c]) continue;
            int cs = 1, rs = 1;
            while (c + cs < cols && !taken[r, c + cs] && V(c + cs, r, r + 1) == null) cs++;
            while (r + rs < rows && Enumerable.Range(c, cs).All(k => !taken[r + rs, k] && H(r + rs, k, k + 1) == null)
                   && Enumerable.Range(c + 1, cs - 1).All(k => V(k, r + rs, r + rs + 1) == null)) rs++;
            for (int a = r; a < r + rs; a++) for (int b = c; b < c + cs; b++) taken[a, b] = true;

            var box = new Box(xs[c], ys[r], xs[c + cs], ys[r + rs]);
            var fill = _fills.LastOrDefault(f => f.Box.Contains(box.Cx, box.Cy) && f.Box.W * f.Box.H > 0.5 * box.W * box.H);
            var inside = _glyphs.Where(g => box.Contains(g.Box.Cx, g.Box.Cy)).ToHashSet(ReferenceEqualityComparer.Instance);
            var letters = _glyphs.Where(inside.Contains).ToList();
            _glyphs.RemoveAll(inside.Contains);
            var content = BuildParagraphs(Rows(BuildSegments(letters)), box.X0, box.X1, true);
            FitIntoCell(content, box.Y0, box.Y1);
            int turn = 0;
            if (content.Count == 0 && _turned.Where(t => box.Contains(t.Glyph.Box.Cx, t.Glyph.Box.Cy)).ToList() is { Count: > 0 } turned)
            {
                // Lay the cell on its side, so its text is horizontal.
                turn = turned[0].Turn;
                content = BuildParagraphs(Rows(BuildSegments(turned.Select(t => turn > 0
                    ? t.Glyph with { Box = new Box(box.Y1 - t.Glyph.Box.Y1, t.Glyph.Box.X0 - box.X0, box.Y1 - t.Glyph.Box.Y0, t.Glyph.Box.X1 - box.X0), Baseline = t.Glyph.Baseline - box.X0 }
                    : t.Glyph with { Box = new Box(t.Glyph.Box.Y0 - box.Y0, box.X1 - t.Glyph.Box.X1, t.Glyph.Box.Y1 - box.Y0, box.X1 - t.Glyph.Box.X0), Baseline = box.X1 - t.Glyph.Baseline }).ToList())),
                    0, box.H, true);
                FitIntoCell(content, 0, box.W);
                foreach (var t in turned) _turned.Remove(t);
            }
            table.Cells.Add(new TableBlock.Cell(r, c, rs, cs, box, fill?.Fill is "FFFFFF" ? null : fill?.Fill,
                Border(H(r, c, c + cs)), Border(V(c, r, r + rs)), Border(H(r + rs, c, c + cs)), Border(V(c + cs, r, r + rs)), content, turn));
        }
        return table;
    }

    /// <summary>Text that sits close to a border must not make its row taller.</summary>
    private static void FitIntoCell(List<Block> content, double top, double bottom)
    {
        foreach (var p in content.OfType<ParaBlock>().Where(p => p.Lines == 1))
        {
            double baseline = p.Top + 0.8 * p.Pitch, room = p.Pitch;
            if (p.Top < top) room = Math.Min(room, (baseline - top) / 0.8);
            if (p.Bottom > bottom - 0.75) room = Math.Min(room, (bottom - 0.75 - baseline) / 0.2);
            p.Pitch = Math.Max(room, p.Pitch / 1.2 * 0.9);
            (p.Top, p.Bottom) = (baseline - 0.8 * p.Pitch, baseline + 0.2 * p.Pitch);
        }
    }

    // ---------------- lines ----------------

    private static bool IsRtl(string s) => s.Any(c => c is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= 'ﻼ');

    private static List<Segment> BuildSegments(List<Glyph> glyphs)
    {
        // Group into lines by baseline, biggest text first so that super- and subscripts join their line.
        var lines = new List<(double Base, double Size, double X0, double X1, List<Glyph> Glyphs)>();
        foreach (var g in glyphs.Where(g => !g.IsSpace).OrderByDescending(g => g.Style.Size).ThenBy(g => g.Box.X0))
        {
            int best = -1;
            double bestD = double.MaxValue;
            for (int i = 0; i < lines.Count; i++)
            {
                var l = lines[i];
                double d = Math.Abs(l.Base - g.Baseline);
                bool near = d < 0.18 * Math.Min(l.Size, g.Style.Size) ||
                            d < 0.45 * l.Size && g.Style.Size < 0.85 * l.Size && g.Box.X0 > l.X0 - (d > 0.25 * l.Size && l.Size < 14 && g.Text.All(char.IsDigit) ? 1.6 : 1) * l.Size && g.Box.X0 < l.X1 + 0.6 * l.Size;
                if (near && d < bestD) (best, bestD) = (i, d);
            }
            if (best < 0) { lines.Add((g.Baseline, g.Style.Size, g.Box.X0, g.Box.X1, [g])); continue; }
            var line = lines[best];
            line.Glyphs.Add(g);
            lines[best] = line with { X0 = Math.Min(line.X0, g.Box.X0), X1 = Math.Max(line.X1, g.Box.X1) };
        }

        var spaces = glyphs.Where(g => g.IsSpace).ToList();
        var result = new List<Segment>();
        foreach (var line in lines.SelectMany(l => SplitAtGaps(l.Glyphs)))
        {
            double em = line.Size;
            var lineSpaces = spaces.Where(s => Math.Abs(s.Baseline - line.Base) < 0.45 * em).ToList();
            // Some programs write no spaces at all and only leave gaps, which are narrow in a tightly set line.
            double letterGap = double.MaxValue;
            if (lineSpaces.Count == 0 && line.Glyphs.Count > 8)
            {
                var gaps = line.Glyphs.Zip(line.Glyphs.Skip(1), (a, b) => b.Box.X0 - a.Box.X1).Order().ToList();
                letterGap = gaps[gaps.Count / 2];
            }
            Segment? seg = null;
            foreach (var g0 in line.Glyphs.OrderBy(g => g.Box.X0))
            {
                var g = g0;
                if (g.Style.Size < 0.85 * em && Math.Abs(g.Baseline - line.Base) > 0.08 * em)
                    g = g with { Style = g.Style with { VertAlign = g.Baseline < line.Base ? 1 : -1, Size = em } };
                double gap = seg == null ? 0 : g.Box.X0 - seg.X1;
                if (seg != null && gap > 1.6 * em) seg = null;
                if (seg == null)
                {
                    seg = new Segment { X0 = g.Box.X0, X1 = g.Box.X1, Baseline = line.Base, Size = em };
                    result.Add(seg);
                }
                else
                {
                    double from = seg.X1;
                    if (gap > 0.25 * em || gap > Math.Max(letterGap, 0) + 0.18 * em || gap > 0.08 * em && lineSpaces.Any(s => s.Box.Cx > from - 0.05 * em && s.Box.Cx < g.Box.X0 + 0.05 * em))
                    {
                        // The wide space of a typewriter font must not end up between words of another font.
                        var prev = seg.Glyphs[^1].Style.Font == "Courier New" && g.Style.Font != "Courier New" ? g.Style : seg.Glyphs[^1].Style;
                        var style = prev == g.Style && prev.VertAlign == 0 ? prev : prev with { Underline = prev.Underline && g.Style.Underline, VertAlign = 0, Link = prev.Link == g.Style.Link ? prev.Link : null };
                        // Typewriter text is aligned with several spaces.
                        int count = style.Font == "Courier New" && seg.Glyphs[^1].Box.W > 0 ? Math.Clamp((int)Math.Round(gap / seg.Glyphs[^1].Box.W), 1, 4) : 1;
                        seg.Glyphs.Add(new Glyph(new string(' ', count), new Box(from, g.Box.Y0, g.Box.X0, g.Box.Y1), line.Base, style));
                    }
                    seg.X1 = Math.Max(seg.X1, g.Box.X1);
                }
                seg.Glyphs.Add(g);
            }
        }
        foreach (var s in result)
            s.Rtl = s.Glyphs.Count(g => IsRtl(g.Text)) is var rtl && rtl > 0 && rtl * 2 > s.Glyphs.Count(g => g.Text.Any(char.IsLetter));
        return result.OrderBy(s => s.Baseline).ThenBy(s => s.X0).ToList();
    }

    /// <summary>Text of another column must not be measured by a big letter that happens to have the same baseline.</summary>
    private static List<(double Base, double Size, List<Glyph> Glyphs)> SplitAtGaps(List<Glyph> glyphs)
    {
        var parts = new List<List<Glyph>>();
        foreach (var g in glyphs.OrderBy(g => g.Box.X0))
        {
            if (parts.Count == 0 || g.Box.X0 - parts[^1].Max(o => o.Box.X1) > 1.6 * Math.Min(g.Style.Size, parts[^1][^1].Style.Size)) parts.Add([]);
            parts[^1].Add(g);
        }
        return parts.Select(p => p.MaxBy(g => g.Style.Size)!).Zip(parts, (big, p) => (big.Baseline, big.Style.Size, p)).ToList();
    }

    private static List<List<Segment>> Rows(IEnumerable<Segment> segs)
    {
        var rows = new List<List<Segment>>();
        foreach (var s in segs.OrderBy(s => s.Baseline))
        {
            if (rows.Count > 0 && Math.Abs(rows[^1][0].Baseline - s.Baseline) < 0.25 * Math.Min(s.Size, rows[^1][0].Size)) rows[^1].Add(s);
            else rows.Add([s]);
        }
        foreach (var r in rows) r.Sort((a, b) => a.X0.CompareTo(b.X0));
        return rows;
    }

    // ---------------- columns ----------------

    private List<Block> BuildBlocks(List<Segment> segs, double x0, double x1, List<TableBlock> tables)
    {
        if (segs.Count == 0) return [];
        if (FindColumns(segs, x0, x1, tables) is not { } c) return BuildParagraphsAround(segs, x0, x1, tables);

        var blocks = BuildBlocks(segs.Where(s => s.Baseline < c.From).ToList(), x0, x1, tables);
        var band = segs.Where(s => s.Baseline >= c.From && s.Baseline <= c.To).ToList();
        var columns = new ColumnsBlock();
        AddColumns(columns, band.Where(s => s.X1 <= c.Gutter).ToList());
        AddColumns(columns, band.Where(s => s.X0 >= c.Gutter).ToList());
        columns.Top = columns.Columns.Min(k => k.Content.Min(b => b.Top));
        columns.Bottom = columns.Columns.Max(k => k.Content.Max(b => b.Bottom));
        blocks.Add(columns);
        blocks.AddRange(BuildBlocks(segs.Where(s => s.Baseline > c.To).ToList(), x0, x1, tables));
        return blocks;
    }

    /// <summary>A table between two lines always separates paragraphs.</summary>
    private List<Block> BuildParagraphsAround(List<Segment> segs, double x0, double x1, List<TableBlock> tables) =>
        Rows(segs).GroupBy(r => tables.Count(t => t.Top < r[0].Baseline)).OrderBy(g => g.Key)
            .SelectMany(g => BuildParagraphs(g.ToList(), x0, x1)).ToList();

    private void AddColumns(ColumnsBlock columns, List<Segment> segs)
    {
        double x0 = segs.Min(s => s.X0), x1 = segs.Max(s => s.X1);
        // Three or more columns: the whole height of this side must split again.
        if (FindColumns(segs, x0, x1, []) is { } c && segs.All(s => s.Baseline >= c.From && s.Baseline <= c.To))
        {
            AddColumns(columns, segs.Where(s => s.X1 <= c.Gutter).ToList());
            AddColumns(columns, segs.Where(s => s.X0 >= c.Gutter).ToList());
            return;
        }
        columns.Columns.Add((new Box(x0, segs[0].Baseline, x1, segs[^1].Baseline), BuildParagraphs(Rows(segs), x0, x1)));
    }

    /// <summary>The tallest stretch of lines with a clear gutter between two bodies of running text.</summary>
    private static (double Gutter, double From, double To)? FindColumns(List<Segment> segs, double x0, double x1, List<TableBlock> tables)
    {
        if (segs.Count < 10) return null;
        (double, double, double)? best = null;
        int bestCount = 0;
        var candidates = segs.Select(s => s.X0).Where(x => x > x0 + 0.15 * (x1 - x0) && x < x1 - 0.15 * (x1 - x0))
            .GroupBy(x => Math.Round(x / 3)).Where(g => g.Count() >= 4).OrderByDescending(g => g.Count()).Take(8).Select(g => g.Min() - 2);
        foreach (double gutter in candidates)
        {
            // Lines that cross the gutter, and tables, end a stretch.
            var stops = segs.Where(s => s.X0 < gutter && s.X1 > gutter - 4).Select(s => s.Baseline)
                .Concat(tables.Select(t => t.Top)).Append(double.MaxValue).Order();
            double prev = double.MinValue;
            foreach (double stop in stops)
            {
                var band = segs.Where(s => s.Baseline > prev + 0.5 && s.Baseline < stop - 0.5).ToList();
                prev = stop;
                var left = band.Where(s => s.X1 <= gutter).ToList();
                var right = band.Where(s => s.X0 >= gutter).ToList();
                if (Math.Min(left.Count, right.Count) < 4 || band.Count <= bestCount || left.Count + right.Count != band.Count) continue;
                if (!Prose(left) || !Prose(right)) continue;
                bestCount = band.Count;
                best = (gutter, band.Min(s => s.Baseline), band.Max(s => s.Baseline));
            }
        }
        return best;

        // Columns of text have mostly full lines. Columns of a table have short entries.
        static bool Prose(List<Segment> side)
        {
            double w = side.Max(s => s.X1) - side.Min(s => s.X0);
            var rows = Rows(side);
            double size = side.Select(s => s.Size).Order().ElementAt(side.Count / 2);
            return w > 10 * size && rows.Count(r => r.Sum(s => s.X1 - s.X0) > 0.7 * w) >= 0.4 * rows.Count;
        }
    }

    // ---------------- paragraphs ----------------

    private static readonly Regex Numbering = new(@"^(\(?([0-9]{1,3}|[a-zA-Z]|[ivxIVX]{1,5})[.)]|[0-9]+(\.[0-9]+)+\.?)$");

    private static readonly Regex Leader = new(@"\s*(\.\s?){5,}\s*(?=[^\s.]{1,6}$)");

    private static bool IsBullet(string s)
    {
        s = s.Trim();
        return s.Length == 1 && "•◦▪▫■□●○‣⁃–—-*➢➤✓✔·o§".Contains(s[0]) || Numbering.IsMatch(s);
    }

    /// <summary>"1. Text" or a bullet close to its text: split, so the text can hang at its own position.</summary>
    private static void SplitBullet(List<Segment> row)
    {
        var s = row[0];
        if (row.Count != 1 || s.Rtl) return;
        int i = s.Glyphs.FindIndex(g => g.IsSpace);
        if (i is < 1 or > 8 || i + 1 >= s.Glyphs.Count || !IsBullet(string.Concat(s.Glyphs.Take(i).Select(g => g.Text)))) return;
        var body = new Segment { Glyphs = s.Glyphs.Skip(i + 1).ToList(), X0 = s.Glyphs[i + 1].Box.X0, X1 = s.X1, Baseline = s.Baseline, Size = s.Size };
        s.Glyphs = s.Glyphs.Take(i).ToList();
        s.X1 = s.Glyphs[^1].Box.X1;
        row.Add(body);
    }

    private List<Block> BuildParagraphs(List<List<Segment>> rows, double x0, double x1, bool cell = false)
    {
        var blocks = new List<Block>();
        if (rows.Count == 0) return blocks;
        double textRight = rows.Max(r => r[^1].X1), textLeft = rows.Min(r => r[0].X0), mid = (x0 + x1) / 2;
        for (int i = 0; i < rows.Count;)
        {
            bool rtl = rows[i].Any(s => s.Rtl);
            // Positions are measured from the side the text starts on.
            double L(Segment s) => rtl ? x0 + x1 - s.X1 : s.X0;
            double R(Segment s) => rtl ? x0 + x1 - s.X0 : s.X1;
            double edge = rtl ? x0 + x1 - textLeft : textRight;

            // Centered lines stay separate paragraphs unless the text clearly wraps.
            bool Centered(List<Segment> r) => r.Count == 1 && Math.Abs((r[0].X0 + r[0].X1) / 2 - mid) < 0.015 * (x1 - x0) + 1 && r[0].X0 - x0 > 0.06 * (x1 - x0) && r[0].X1 < x1 - 0.06 * (x1 - x0);

            var lines = new List<List<Segment>> { rows[i] };
            bool centered = Centered(rows[i]);
            if (!centered) SplitBullet(rows[i]);
            bool bullet = !rtl && rows[i].Count == 2 && IsBullet(rows[i][0].Text);
            double bodyLeft = bullet ? rows[i][1].X0 : double.NaN, pitch = 0;
            while (!centered && i + lines.Count < rows.Count && (lines[0].Count == 1 || bullet))
            {
                var next = rows[i + lines.Count];
                if (next.Count != 1 || next[0].Rtl != rtl) break;
                var (p, n) = (lines[^1][^1], next[0]);
                double d = n.Baseline - p.Baseline;
                if (Leader.IsMatch(p.Text)) break;
                if (cell && !p.Text.Contains(' ') && !n.Text.Contains(' ')) break;   // a list of values
                if (Math.Abs(p.Size - n.Size) > 0.6 || d > 1.75 * n.Size || d < 0.8 * n.Size) break;
                if (pitch > 0 && Math.Abs(d - pitch) > 0.12 * pitch) break;
                int space = n.Text.IndexOf(' ');
                if (space > 0 && IsBullet(n.Text[..space])) break;
                if (!double.IsNaN(bodyLeft) ? Math.Abs(L(n) - bodyLeft) > 2.5 : Math.Abs(L(n) - L(p)) > 5 * n.Size) break;
                // Would the next line's first word have fit? Then the author ended the paragraph here.
                if (R(p) + 0.25 * p.Size + n.FirstWordWidth() < edge - 0.4 * n.Size) break;
                var (ps, ns) = (p.Main, n.Main);
                if (ps.Bold != ns.Bold && ps.Font == ns.Font && lines.Count == 1 && !p.Glyphs.Any(g => !g.IsSpace && g.Style.Bold == ns.Bold)) break;
                if (double.IsNaN(bodyLeft)) bodyLeft = L(n);
                if (pitch == 0) pitch = d;
                lines.Add(next);
            }
            blocks.Add(MakeParagraph(lines, x0, x1, rtl, bullet, bodyLeft, pitch, centered, edge, cell));
            i += lines.Count;
        }
        // Lines closer together than usual: less height for single lines, so they don't push the next one down.
        for (int k = 0; k + 1 < blocks.Count; k++)
            if (blocks[k] is ParaBlock { Lines: 1 } p && blocks[k + 1].Top < p.Bottom)
            {
                double baseline = p.Top + 0.8 * p.Pitch;
                p.Pitch = Math.Max(p.Pitch / 1.2 * 0.95, Math.Min(p.Pitch, (blocks[k + 1].Top - baseline) / 0.2));
                (p.Top, p.Bottom) = (baseline - 0.8 * p.Pitch, baseline + 0.2 * p.Pitch);
            }
        return blocks;
    }

    private ParaBlock MakeParagraph(List<List<Segment>> lines, double x0, double x1, bool rtl, bool bullet, double bodyLeft, double pitch, bool centered, double edge, bool cell)
    {
        double Lx(Segment s) => rtl ? x0 + x1 - s.X1 : s.X0;
        double Rx(Segment s) => rtl ? x0 + x1 - s.X0 : s.X1;
        List<Segment> Order(List<Segment> row) => rtl ? row.AsEnumerable().Reverse().ToList() : row;

        pitch = pitch == 0 ? 1.2 * lines[0].Max(s => s.Size) : (lines[^1][0].Baseline - lines[0][0].Baseline) / (lines.Count - 1);
        var p = new ParaBlock { Pitch = pitch, Rtl = rtl, Lines = lines.Count, Top = lines[0][0].Baseline - 0.8 * pitch };
        p.Bottom = p.Top + pitch * lines.Count;
        p.First = Lx(Order(lines[0])[0]);
        p.Left = double.IsNaN(bodyLeft) ? p.First : bodyLeft;
        p.Right = lines.Max(l => l.Max(Rx));
        if ((lines.Count >= 3 || lines.Count == 2 && Math.Abs(lines[0].Max(Rx) - edge) < 1) && lines.SkipLast(1).All(l => Math.Abs(Rx(Order(l)[^1]) - p.Right) < 1.5)) p.Align = "both";
        if (centered) p.Align = "center";
        else if (lines.Count == 1 && lines[0].Count == 1 && !rtl && p.First - x0 > 0.3 * (x1 - x0) && Math.Abs(p.Right - x1) < 2.5) p.Align = "right";
        else if (cell && lines.Count == 1 && lines[0].Count == 1 && !rtl && x1 - p.Right < 10 && p.First - x0 > 2 * (x1 - p.Right) + 4) p.Align = "right";

        var chunks = new List<Chunk>();
        var lastSegments = new List<(int From, int To, double Start)>();   // the part of each line where it can break
        for (int li = 0; li < lines.Count; li++)
        {
            var row = Order(lines[li]);
            for (int si = 0; si < row.Count; si++)
            {
                if (si > 0)
                {
                    if (!bullet || li > 0) p.Tabs.Add(Lx(row[si]));   // a hanging indent already is a tab stop
                    chunks.Add(new Chunk("\t", row[si].Main with { Underline = false, Link = null, VertAlign = 0 }, false, 0));
                }
                int from = chunks.Count;
                if (rtl || lines.Count > 1 || si < row.Count - 1 || !UseLeaderTab(chunks, row[si], p)) AddChunks(row[si], rtl, chunks);
                if (si == row.Count - 1) lastSegments.Add((from, chunks.Count, Lx(row[si])));
            }
            if (li == lines.Count - 1) continue;
            // Join lines: undo hyphenation, otherwise add a space.
            var last = chunks[^1];
            var next = Order(lines[li + 1])[0];
            if (last.Text.Length > 1 && (last.Text[^1] == '­' || last.Text[^1] is '-' or '‐' && char.IsLower(last.Text[^2]) && char.IsLower(next.Text[0])))
                chunks[^1] = last with { Text = last.Text[..^1] + '\u00AD' };   // Word shows a soft hyphen only at a line's end
            else if (!IsCjk(last.Text[^1]))
                chunks.Add(new Chunk(" ", last.Style with { VertAlign = 0, Underline = last.Style.Underline && next.Main.Underline }, last.Rtl, 0));
        }

        // One spacing per style, so a paragraph isn't chopped into a run per word.
        var spacing = chunks.Where(c => c.Width > 0 && !c.Rtl && (c.Text != " " || p.Align != "both")).GroupBy(c => c.Style)
            .ToDictionary(g => g.Key, g => _fonts.Spacing(g.Key, g.Select(c => (c.Text, c.Width))));
        for (int k = 0; k < chunks.Count; k++)
            if (!chunks[k].Rtl && chunks[k].Text != "\t") chunks[k] = chunks[k] with { Spacing = spacing.GetValueOrDefault(chunks[k].Style) };
        if (lines.Count > 1 && !rtl) KeepLineBreaks(p, chunks, lastSegments);
        foreach (var c in chunks)
        {
            if (p.Runs.Count > 0 && p.Runs[^1].Style == c.Style && p.Runs[^1].Rtl == c.Rtl && Math.Abs(p.Runs[^1].Spacing - c.Spacing) < 0.01 && c.Text != "\t" && p.Runs[^1].Text != "\t")
                p.Runs[^1] = p.Runs[^1] with { Text = p.Runs[^1].Text + c.Text };
            else p.Runs.Add(new Run(c.Text, c.Style, c.Rtl, c.Spacing));
        }
        return p;
    }

    private static bool IsCjk(char c) => c is >= '⺀' and <= '鿿' or >= '＀' and <= '￯';

    private sealed record Chunk(string Text, RunStyle Style, bool Rtl, double Width, double Spacing = 0);

    /// <summary>Replaces "Title ........ 12" by a tab that Word fills with dots.</summary>
    private static bool UseLeaderTab(List<Chunk> chunks, Segment seg, ParaBlock p)
    {
        var m = Leader.Match(seg.Text);
        // Glyphs may hold several characters, so find the glyphs the match covers.
        int at = 0, first = -1, last = -1;
        for (int i = 0; i < seg.Glyphs.Count && m.Success; i++)
        {
            if (at >= m.Index && first < 0) first = i;
            at += seg.Glyphs[i].Text.Length;
            if (at == m.Index + m.Length) last = i + 1;
        }
        if (first <= 0 || last <= first || last >= seg.Glyphs.Count) return false;
        AddChunks(new Segment { Glyphs = seg.Glyphs[..first] }, false, chunks);
        chunks.Add(new Chunk("\t", seg.Glyphs[last].Style with { Underline = false }, false, 0));
        AddChunks(new Segment { Glyphs = seg.Glyphs[last..] }, false, chunks);
        p.LeaderTab = p.Right;
        return true;
    }

    /// <summary>Makes every line end where it ended in the PDF, by the right indent and, if needed, tiny spacing changes.</summary>
    private void KeepLineBreaks(ParaBlock p, List<Chunk> chunks, List<(int From, int To, double Start)> lines)
    {
        double Width(IEnumerable<Chunk> cs) => cs.Sum(c => _fonts.Width(c.Style, c.Text) + c.Spacing * c.Text.Length);
        // What would have to fit to pull the next line's first word up.
        double NextWord(int i)
        {
            var next = chunks.Skip(lines[i + 1].From).Take(lines[i + 1].To - lines[i + 1].From).TakeWhile(c => c.Text != " ").ToList();
            int hyphen = next.Count == 0 ? -1 : next[0].Text.IndexOf('-');
            if (hyphen > 0) next = [next[0] with { Text = next[0].Text[..(hyphen + 1)] }];
            bool space = chunks[lines[i + 1].From - 1].Text == " ";
            return Width(next) + (space ? Width([chunks[lines[i + 1].From - 1]]) : 0);
        }
        var widths = lines.Select(l => Width(chunks.Skip(l.From).Take(l.To - l.From))).ToArray();
        if (p.Align == "left")
        {
            double need = widths.Select((w, i) => lines[i].Start + w).Max();
            double limit = Enumerable.Range(0, lines.Count - 1).Min(i => lines[i].Start + widths[i] + NextWord(i));
            double min = Math.Max(p.Left, p.First) + 10;
            p.Right = Math.Max(min, need + 0.5 < limit ? (need + Math.Min(limit, need + 12)) / 2 : Math.Min(p.Right + 1, need + 0.5));
        }
        for (int i = 0; i < lines.Count && p.Align != "center"; i++)
        {
            double room = p.Right - lines[i].Start;
            int chars = chunks.Skip(lines[i].From).Take(lines[i].To - lines[i].From).Sum(c => c.Text.Length);
            double change = 0;
            // Word squeezes the spaces of justified lines a little to fit another word in.
            double squeeze = p.Align == "both" ? 0.07 * widths[i] : 0.5;
            double slack = p.Align == "both" || widths[i] > room - 0.2 ? Math.Max(0.2, 0.006 * room) : 0.2;   // fonts never measure quite the same
            if (widths[i] > room - slack) change = Math.Floor((room - slack - widths[i]) / chars * 20) / 20;
            else if (i < lines.Count - 1 && widths[i] + NextWord(i) is var both && both < room + squeeze)
                change = Math.Min(Math.Ceiling((room + squeeze - both) / chars * 20) / 20, Math.Floor((room - slack - widths[i]) / chars * 20) / 20);
            if (Math.Abs(change) > 0.06 * chunks[lines[i].From].Style.Size) change = 0;
            if (i < lines.Count - 1 && widths[i] + change * chars + NextWord(i) < room + 0.6 * squeeze)
            {
                // Too close to call. Tie a short word to the one after it; if there's none, break the line.
                int join = lines[i + 1].From - 1, after = lines[i + 1].From, stop = lines[i + 1].To;
                var ties = new List<int>();
                double group = 0;
                for (; after < stop && group <= room + squeeze - widths[i] - change * chars; after++)
                {
                    if (chunks[after].Text == " ") ties.Add(after);
                    group += Width([chunks[after]]);
                }
                if (after < stop && ties.Count <= 3) foreach (int t in ties) chunks[t] = chunks[t] with { Text = "\u00A0" };
                else if (chunks[join].Text == " ") chunks[join] = chunks[join] with { Text = "\n" };
            }
            if (Math.Abs(change) < 0.01) continue;
            for (int k = lines[i].From; k < lines[i].To; k++) chunks[k] = chunks[k] with { Spacing = chunks[k].Spacing + change };
        }
    }

    /// <summary>Splits a segment into words of one style, in reading order. PDFs place right-to-left text in visual order.</summary>
    private static void AddChunks(Segment seg, bool rtlPara, List<Chunk> chunks)
    {
        var pieces = new List<(List<Glyph> Glyphs, bool Rtl)>();
        if (!seg.Glyphs.Any(g => IsRtl(g.Text))) pieces.Add((seg.Glyphs, false));
        else
        {
            // Spaces and punctuation between two letters of the same direction go with them.
            bool current = rtlPara;
            var neutral = new List<Glyph>();
            foreach (var g in seg.Glyphs)
            {
                bool rtl = IsRtl(g.Text);
                if (!rtl && !g.Text.Any(char.IsLetterOrDigit)) { neutral.Add(g); continue; }
                Append(neutral, pieces.Count > 0 && current == rtl ? rtl : rtlPara);
                neutral.Clear();
                Append([g], rtl);
                current = rtl;
            }
            Append(neutral, rtlPara);
            if (rtlPara) pieces.Reverse();
            foreach (var p in pieces.Where(p => p.Rtl)) p.Glyphs.Reverse();

            void Append(List<Glyph> glyphs, bool rtl)
            {
                if (glyphs.Count == 0) return;
                if (pieces.Count > 0 && pieces[^1].Rtl == rtl) pieces[^1].Glyphs.AddRange(glyphs);
                else pieces.Add((new List<Glyph>(glyphs), rtl));
            }
        }

        foreach (var (glyphs, rtl) in pieces)
        {
            var word = new StringBuilder();
            RunStyle? style = null;
            double from = 0, to = 0;
            void Flush()
            {
                if (word.Length > 0) chunks.Add(new Chunk(word.ToString(), style!, rtl, to - from));
                word.Clear();
                style = null;
            }
            foreach (var g in glyphs)
            {
                if (g.IsSpace) { Flush(); chunks.Add(new Chunk(g.Text, g.Style, rtl, g.Box.W)); continue; }
                if (style != g.Style) { Flush(); style = g.Style; from = g.Box.X0; }
                word.Append(rtl ? Mirror(g.Text) : g.Text);
                to = g.Box.X1;
            }
            Flush();
        }
    }

    private static string Mirror(string s) => s switch { "(" => ")", ")" => "(", "[" => "]", "]" => "[", "{" => "}", "}" => "{", "<" => ">", ">" => "<", _ => s };
}
