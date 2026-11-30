using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace HoverConvert.Conversion;

/// <summary>Writes the .docx package. Word measures in twips (1/20 pt), half-points and EMU (1/12700 pt).</summary>
internal sealed class DocxWriter : IDisposable
{
    private const string Header = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";
    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
    private const string Ns = W +
        " xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"" +
        " xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\"" +
        " xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"" +
        " xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"" +
        " xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"" +
        " xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\"";
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const double MaxPage = 1584;   // Word's limit: 22 inches

    private readonly ZipArchive _zip;
    private readonly StringBuilder _body = new(), _rels = new();
    private readonly Dictionary<string, string> _links = [], _images = [];
    private int _id;
    private string _prefix = "";   // runs to put at the start of the next paragraph: drawings, column breaks

    public DocxWriter(string path) => _zip = new ZipArchive(new FileStream(path, FileMode.Create), ZipArchiveMode.Create);

    private static string I(double points) => ((long)Math.Round(points * 20)).ToString(CultureInfo.InvariantCulture);
    private static string Emu(double points) => ((long)Math.Round(Math.Max(points, 0.1) * 12700)).ToString(CultureInfo.InvariantCulture);
    private static string EmuPos(double points) => ((long)Math.Round(points * 12700)).ToString(CultureInfo.InvariantCulture);

    public void AddPage(PageLayout page, bool last, Func<Box, byte[]> crop)
    {
        double left = Math.Max(0, page.Content.X0), right = Math.Max(0, page.Width - page.Content.X1), top = Math.Max(0, page.Content.Y0);
        // As little bottom margin as possible: nothing may spill onto an extra page.
        double bottom = Math.Clamp(page.Height - page.Content.Y1 - 30, 0, 18);

        var drawings = new StringBuilder();
        foreach (var s in page.Shapes.OrderBy(s => s.Stroke == null && s.Box.H * s.Box.W < 40)) drawings.Append(ShapeXml(s));
        foreach (var p in page.Pictures) drawings.Append(PictureXml(p.Box, p.Data ?? crop(p.Box)));
        _prefix = drawings.ToString();

        double cursor = top;
        bool first = true;
        var flow = new List<Block>();
        foreach (var block in page.Blocks)
        {
            if (block is not ColumnsBlock columns) { flow.Add(block); continue; }
            if (flow.Count > 0)
            {
                cursor = Flow(flow, left, page.Width - right, cursor);
                Spacer(1, SectPr(page, left, right, top, bottom, null, first));
                (first, cursor) = (false, cursor + 1);
                flow.Clear();
            }
            double end = cursor;
            for (int c = 0; c < columns.Columns.Count; c++)
            {
                var (area, content) = columns.Columns[c];
                if (c > 0) _prefix = "<w:r><w:br w:type=\"column\"/></w:r>";
                end = Math.Max(end, Flow(content, area.X0, area.X1, cursor));
            }
            Spacer(1, SectPr(page, columns.Columns[0].Area.X0, page.Width - columns.Columns[^1].Area.X1, top, bottom,
                columns.Columns.Select(c => c.Area).ToList(), first));
            (first, cursor) = (false, end + 1);
        }
        Flow(flow, left, page.Width - right, cursor);
        string sect = SectPr(page, left, right, top, bottom, null, first);
        Spacer(1, last ? "" : sect);
        if (last) _body.Append(sect);   // the last section is described at the end of the body
    }

    private void Spacer(double height, string sectPr = "")
    {
        _body.Append($"<w:p><w:pPr><w:spacing w:before=\"{I(height - 1)}\" w:after=\"0\" w:line=\"20\" w:lineRule=\"exact\"/><w:rPr><w:sz w:val=\"2\"/></w:rPr>{sectPr}</w:pPr>{_prefix}</w:p>");
        _prefix = "";
    }

    private static string SectPr(PageLayout page, double left, double right, double top, double bottom, List<Box>? columns, bool newPage)
    {
        double w = Math.Min(page.Width, MaxPage), h = Math.Min(page.Height, MaxPage);
        var sb = new StringBuilder("<w:sectPr>");
        sb.Append($"<w:type w:val=\"{(newPage ? "nextPage" : "continuous")}\"/>");
        sb.Append($"<w:pgSz w:w=\"{I(w)}\" w:h=\"{I(h)}\"{(w > h ? " w:orient=\"landscape\"" : "")}/>");
        sb.Append($"<w:pgMar w:top=\"{I(top)}\" w:right=\"{I(right)}\" w:bottom=\"{I(bottom)}\" w:left=\"{I(left)}\" w:header=\"0\" w:footer=\"0\" w:gutter=\"0\"/>");
        if (columns != null)
        {
            sb.Append($"<w:cols w:num=\"{columns.Count}\" w:equalWidth=\"0\">");
            for (int i = 0; i < columns.Count; i++)
                sb.Append($"<w:col w:w=\"{I(columns[i].W)}\" w:space=\"{(i + 1 < columns.Count ? I(Math.Max(0, columns[i + 1].X0 - columns[i].X1)) : "0")}\"/>");
            sb.Append("</w:cols>");
        }
        return sb.Append("</w:sectPr>").ToString();
    }

    /// <summary>Writes blocks below each other. The cursor follows where Word is on the page, so positions can't drift.</summary>
    private double Flow(List<Block> blocks, double x0, double x1, double cursor)
    {
        foreach (var b in blocks)
        {
            double before = Math.Max(0, b.Top - cursor);
            if (b is ParaBlock p)
            {
                _body.Append(ParaXml(p, x0, x1, before));
                cursor += before + p.Pitch * p.Lines;
            }
            else if (b is TableBlock t)
            {
                // A table has no space before it. The spacer also keeps two tables apart.
                double gap = Math.Max(1, before);
                Spacer(gap);
                _body.Append(TableXml(t, x0));
                cursor += gap + t.Area.H;
            }
        }
        return cursor;
    }

    // ---------------- text ----------------

    private string ParaXml(ParaBlock p, double x0, double x1, double before)
    {
        var sb = new StringBuilder("<w:p><w:pPr><w:widowControl w:val=\"0\"/>");
        var tabs = p.Tabs.Select(t => t - x0).Where(t => t > 0).Distinct().Order().ToList();
        if (tabs.Count > 0 || p.LeaderTab != null)
            sb.Append("<w:tabs>").AppendJoin("", tabs.Select(t => $"<w:tab w:val=\"left\" w:pos=\"{I(t)}\"/>"))
              .Append(p.LeaderTab is { } lt ? $"<w:tab w:val=\"right\" w:leader=\"dot\" w:pos=\"{I(lt - x0)}\"/>" : "").Append("</w:tabs>");
        if (p.Rtl) sb.Append("<w:bidi/>");
        sb.Append($"<w:spacing w:before=\"{I(before)}\" w:after=\"0\" w:line=\"{I(p.Pitch)}\" w:lineRule=\"exact\"/>");
        double left = p.Left - x0, first = p.First - p.Left, right = x1 - p.Right;
        if (p.Align is "center" or "right") (left, first, right) = (0, 0, p.Align == "center" ? 0 : right);
        // A single line must not wrap because the font is a little wider; a paragraph must wrap where it did.
        else if (p.LeaderTab != null) right = 0;
        else if (p.Lines == 1) right = Math.Min(0, right) - Math.Max(12, 0.06 * (x1 - x0));
        sb.Append($"<w:ind w:left=\"{I(left)}\" w:right=\"{I(right)}\" {(first >= 0 ? "w:firstLine" : "w:hanging")}=\"{I(Math.Abs(first))}\"/>");
        if (p.Align != "left") sb.Append($"<w:jc w:val=\"{p.Align}\"/>");
        sb.Append("</w:pPr>").Append(_prefix);
        _prefix = "";

        string? link = null;
        foreach (var run in p.Runs)
        {
            if (run.Style.Link != link)
            {
                if (link != null) sb.Append("</w:hyperlink>");
                link = run.Style.Link;
                if (link != null) sb.Append($"<w:hyperlink r:id=\"{LinkId(link)}\">");
            }
            sb.Append(RunXml(run));
        }
        if (link != null) sb.Append("</w:hyperlink>");
        return sb.Append("</w:p>").ToString();
    }

    private static string RunXml(Run run)
    {
        var s = run.Style;
        string font = Escape(s.Font), size = Math.Max(2, Math.Round(s.Size * 2)).ToString(CultureInfo.InvariantCulture);
        var sb = new StringBuilder($"<w:r><w:rPr><w:rFonts w:ascii=\"{font}\" w:hAnsi=\"{font}\" w:cs=\"{font}\"/>");
        if (s.Bold) sb.Append("<w:b/><w:bCs/>");
        if (s.Italic) sb.Append("<w:i/><w:iCs/>");
        if (s.Color != "000000") sb.Append($"<w:color w:val=\"{s.Color}\"/>");
        if (run.Spacing != 0) sb.Append($"<w:spacing w:val=\"{I(run.Spacing)}\"/>");
        sb.Append($"<w:sz w:val=\"{size}\"/><w:szCs w:val=\"{size}\"/>");
        if (s.Underline) sb.Append("<w:u w:val=\"single\"/>");
        if (s.VertAlign != 0) sb.Append($"<w:vertAlign w:val=\"{(s.VertAlign > 0 ? "superscript" : "subscript")}\"/>");
        if (run.Rtl) sb.Append("<w:rtl/>");
        sb.Append("</w:rPr>");
        sb.Append(run.Text == "\t" ? "<w:tab/>" : string.Join("<w:br/>", run.Text.Split('\n').Select(line => string.Join("<w:softHyphen/>",
            line.Split('\u00AD').Select(t => t.Length == 0 ? "" : $"<w:t xml:space=\"preserve\">{Escape(t)}</w:t>")))));
        return sb.Append("</w:r>").ToString();
    }

    private string LinkId(string uri)
    {
        if (_links.TryGetValue(uri, out string? id)) return id;
        _links[uri] = id = "rId" + ++_id;
        _rels.Append($"<Relationship Id=\"{id}\" Type=\"{Office}/hyperlink\" Target=\"{Escape(new Uri(uri).AbsoluteUri)}\" TargetMode=\"External\"/>");
        return id;
    }

    // ---------------- tables ----------------

    private string TableXml(TableBlock t, double x0)
    {
        int rows = t.Ys.Length - 1, cols = t.Xs.Length - 1;
        var sb = new StringBuilder("<w:tbl><w:tblPr>");
        sb.Append($"<w:tblW w:w=\"{I(t.Area.W)}\" w:type=\"dxa\"/><w:tblInd w:w=\"{I(t.Xs[0] - x0)}\" w:type=\"dxa\"/><w:tblLayout w:type=\"fixed\"/>");
        sb.Append("<w:tblCellMar><w:left w:w=\"0\" w:type=\"dxa\"/><w:right w:w=\"0\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr><w:tblGrid>");
        for (int c = 0; c < cols; c++) sb.Append($"<w:gridCol w:w=\"{I(t.Xs[c + 1] - t.Xs[c])}\"/>");
        sb.Append("</w:tblGrid>");
        for (int r = 0; r < rows; r++)
        {
            bool turned = t.Cells.Any(k => k.Turn != 0 && k.Row == r && k.RowSpan == 1);   // else the row would grow with the text
            // A row is as much taller as its border is thick.
            double border = t.Cells.Where(k => k.Row == r && k.BTop != null).Select(k => int.Parse(k.BTop!.Split(':')[0]) / 8.0).DefaultIfEmpty(0).Max();
            sb.Append($"<w:tr><w:trPr><w:cantSplit/><w:trHeight w:val=\"{I(Math.Max(1, t.Ys[r + 1] - t.Ys[r] - border))}\" w:hRule=\"{(turned ? "exact" : "atLeast")}\"/></w:trPr>");
            for (int c = 0; c < cols;)
            {
                var cell = t.Cells.First(k => k.Row <= r && r < k.Row + k.RowSpan && k.Col <= c && c < k.Col + k.ColSpan);
                sb.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{I(cell.Box.W)}\" w:type=\"dxa\"/>");
                if (cell.ColSpan > 1) sb.Append($"<w:gridSpan w:val=\"{cell.ColSpan}\"/>");
                if (cell.RowSpan > 1) sb.Append(cell.Row == r ? "<w:vMerge w:val=\"restart\"/>" : "<w:vMerge/>");
                sb.Append("<w:tcBorders>").Append(Border("top", cell.BTop)).Append(Border("left", cell.BLeft))
                  .Append(Border("bottom", cell.BBottom)).Append(Border("right", cell.BRight)).Append("</w:tcBorders>");
                if (cell.Fill != null) sb.Append($"<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"{cell.Fill}\"/>");
                if (cell.Turn != 0) sb.Append($"<w:textDirection w:val=\"{(cell.Turn > 0 ? "btLr" : "tbRl")}\"/>");
                sb.Append("</w:tcPr>");
                // Turned cells have coordinates of their own.
                var (x0c, x1c, cursor) = cell.Turn == 0 ? (cell.Box.X0, cell.Box.X1, cell.Box.Y0) : (0, cell.Box.H, 0);
                var content = cell.Row == r ? cell.Content.OfType<ParaBlock>().ToList() : [];
                foreach (var p in content)
                {
                    double before = Math.Max(0, p.Top - cursor);
                    if (cell.Turn != 0 && p == content[0] && before >= 1)
                    {
                        // Space before the first line of a turned cell isn't kept by every program.
                        sb.Append($"<w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\" w:line=\"{I(before)}\" w:lineRule=\"exact\"/><w:rPr><w:sz w:val=\"2\"/></w:rPr></w:pPr></w:p>");
                        (cursor, before) = (cursor + before, 0);
                    }
                    sb.Append(ParaXml(p, x0c, x1c, before));
                    cursor += before + p.Pitch * p.Lines;
                }
                if (content.Count == 0) sb.Append("<w:p><w:pPr><w:spacing w:line=\"20\" w:lineRule=\"exact\"/><w:rPr><w:sz w:val=\"2\"/></w:rPr></w:pPr></w:p>");
                sb.Append("</w:tc>");
                c = cell.Col + cell.ColSpan;
            }
            sb.Append("</w:tr>");
        }
        return sb.Append("</w:tbl>").ToString();
    }

    private static string Border(string side, string? spec)
    {
        if (spec == null) return $"<w:{side} w:val=\"nil\"/>";
        var p = spec.Split(':');
        return $"<w:{side} w:val=\"single\" w:sz=\"{p[0]}\" w:space=\"0\" w:color=\"{p[1]}\"/>";
    }

    // ---------------- drawings ----------------

    private string AnchorXml(Box b, string graphic)
    {
        int id = ++_id;
        return $"<w:drawing><wp:anchor distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\" simplePos=\"0\" relativeHeight=\"{id}\" behindDoc=\"1\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\">" +
               "<wp:simplePos x=\"0\" y=\"0\"/>" +
               $"<wp:positionH relativeFrom=\"page\"><wp:posOffset>{EmuPos(b.X0)}</wp:posOffset></wp:positionH>" +
               $"<wp:positionV relativeFrom=\"page\"><wp:posOffset>{EmuPos(b.Y0)}</wp:posOffset></wp:positionV>" +
               $"<wp:extent cx=\"{Emu(b.W)}\" cy=\"{Emu(b.H)}\"/><wp:wrapNone/><wp:docPr id=\"{id}\" name=\"Drawing {id}\"/><wp:cNvGraphicFramePr/>" +
               $"<a:graphic>{graphic}</a:graphic></wp:anchor></w:drawing>";
    }

    private static string Geometry(Box b, string shape = "rect") =>
        $"<a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{Emu(b.W)}\" cy=\"{Emu(b.H)}\"/></a:xfrm><a:prstGeom prst=\"{shape}\"><a:avLst/></a:prstGeom>";

    private string PictureXml(Box b, byte[] data)
    {
        string key = System.Convert.ToHexString(SHA256.HashData(data));
        if (!_images.TryGetValue(key, out string? rid))
        {
            string name = $"image{_images.Count + 1}.{(data is [0xFF, 0xD8, ..] ? "jpeg" : "png")}";
            _images[key] = rid = "rId" + ++_id;
            _rels.Append($"<Relationship Id=\"{rid}\" Type=\"{Office}/image\" Target=\"media/{name}\"/>");
            using var s = _zip.CreateEntry("word/media/" + name, CompressionLevel.Fastest).Open();
            s.Write(data);
        }
        return "<w:r>" + AnchorXml(b,
            "<a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic><pic:nvPicPr><pic:cNvPr id=\"0\" name=\"Picture\"/><pic:cNvPicPr/></pic:nvPicPr>" +
            $"<pic:blipFill><a:blip r:embed=\"{rid}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr>{Geometry(b)}</pic:spPr></pic:pic></a:graphicData>") + "</w:r>";
    }

    private static string Solid(string color) => $"<a:solidFill><a:srgbClr val=\"{color}\"/></a:solidFill>";

    private string ShapeXml(Shape s) =>
        "<w:r><mc:AlternateContent><mc:Choice Requires=\"wps\">" + AnchorXml(s.Box,
            "<a:graphicData uri=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\"><wps:wsp><wps:cNvSpPr/><wps:spPr>" +
            Geometry(s.Box, s.Round ? "roundRect" : "rect") + (s.Fill == null ? "<a:noFill/>" : Solid(s.Fill)) +
            (s.Stroke == null ? "<a:ln><a:noFill/></a:ln>" : $"<a:ln w=\"{Emu(s.StrokeWidth)}\">{Solid(s.Stroke)}</a:ln>") + "</wps:spPr><wps:bodyPr/></wps:wsp></a:graphicData>") +
        "</mc:Choice></mc:AlternateContent></w:r>";

    // ---------------- package ----------------

    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(c).Append(s[++i]); continue; }
            if (char.IsSurrogate(c) || c < ' ' || c is '￾' or '￿') continue;
            sb.Append(c switch { '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", '"' => "&quot;", _ => c.ToString() });
        }
        return sb.ToString();
    }

    private void Part(string name, string content)
    {
        using var w = new StreamWriter(_zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        w.Write(Header + content);
    }

    public void Dispose()
    {
        const string ml = "application/vnd.openxmlformats-officedocument.wordprocessingml.";
        Part("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"png\" ContentType=\"image/png\"/><Default Extension=\"jpeg\" ContentType=\"image/jpeg\"/>" +
            $"<Override PartName=\"/word/document.xml\" ContentType=\"{ml}document.main+xml\"/>" +
            $"<Override PartName=\"/word/styles.xml\" ContentType=\"{ml}styles+xml\"/>" +
            $"<Override PartName=\"/word/settings.xml\" ContentType=\"{ml}settings+xml\"/></Types>");
        const string rels = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">";
        Part("_rels/.rels", rels + $"<Relationship Id=\"rId1\" Type=\"{Office}/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
        Part("word/_rels/document.xml.rels", rels + $"<Relationship Id=\"rIdS\" Type=\"{Office}/styles\" Target=\"styles.xml\"/>" +
            $"<Relationship Id=\"rIdT\" Type=\"{Office}/settings\" Target=\"settings.xml\"/>" + _rels + "</Relationships>");
        Part("word/styles.xml", $"<w:styles {W}><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Arial\" w:hAnsi=\"Arial\" w:cs=\"Arial\"/><w:sz w:val=\"20\"/></w:rPr></w:rPrDefault>" +
            "<w:pPrDefault><w:pPr><w:spacing w:before=\"0\" w:after=\"0\"/></w:pPr></w:pPrDefault></w:docDefaults>" +
            "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:qFormat/></w:style></w:styles>");
        Part("word/settings.xml", $"<w:settings {W}><w:compat><w:compatSetting w:name=\"compatibilityMode\" w:uri=\"http://schemas.microsoft.com/office/word\" w:val=\"15\"/></w:compat></w:settings>");
        Part("word/document.xml", $"<w:document {Ns}><w:body>{_body}</w:body></w:document>");
        _zip.Dispose();
    }
}
