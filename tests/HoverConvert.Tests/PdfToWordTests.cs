#pragma warning disable xUnit1051 // these conversions are short; no need to pass the test's token
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using HoverConvert.Conversion;
using SkiaSharp;

namespace HoverConvert.Tests;

/// <summary>PDF to Word: the result must be ordinary, editable text.</summary>
public sealed class PdfToWordTests : IDisposable
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "HoverConvertTests_" + Guid.NewGuid().ToString("N"));

    public PdfToWordTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string At(string name) => Path.Combine(_dir, name);

    private static Task<ConversionOutcome> Convert(string source) =>
        Converter.ConvertAsync(source, ConversionCatalog.GetOptions(source).Single(o => o.TargetExt == "docx"), default);

    private string Draw(Action<SKCanvas> draw)
    {
        using (var stream = File.Create(At("doc.pdf")))
        using (var doc = SKDocument.CreatePdf(stream))
        {
            draw(doc.BeginPage(595, 842));
            doc.EndPage();
            doc.Close();
        }
        return At("doc.pdf");
    }

    private static void Text(SKCanvas c, string text, float x, float y, float size = 12, bool bold = false)
    {
        using var face = SKTypeface.FromFamilyName("Arial", bold ? SKFontStyle.Bold : SKFontStyle.Normal);
        using var font = new SKFont(face, size);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        c.DrawText(text, x, y, SKTextAlign.Left, font, paint);
    }

    /// <summary>Converts the page and returns the document's body, after checking that nothing in it floats as a text box.</summary>
    private async Task<XElement> Body(Action<SKCanvas> draw)
    {
        var result = await Convert(Draw(draw));
        using var zip = ZipFile.OpenRead(result.OutputPath);
        foreach (var part in zip.Entries.Where(e => e.FullName.EndsWith(".xml") || e.FullName.EndsWith(".rels")))
        {
            using var s = part.Open();
            XDocument.Load(s);
        }
        using var stream = zip.GetEntry("word/document.xml")!.Open();
        var root = XDocument.Load(stream).Root!;
        string[] banned = ["txbx", "txbxContent", "textbox", "oMath", "oMathPara", "framePr", "WordArt"];
        Assert.DoesNotContain(root.Descendants(), e => banned.Contains(e.Name.LocalName));
        return root.Element(W + "body")!;
    }

    private static string TextOf(XElement e) => string.Concat(e.Descendants(W + "t").Select(t => t.Value)).Replace('\u00A0', ' ');

    private static List<string> Paragraphs(XElement body) =>
        body.Descendants(W + "p").Select(TextOf).Where(t => t.Trim().Length > 0).ToList();

    [Fact]
    public async Task Wrapped_lines_become_one_paragraph()
    {
        string[] lines =
        [
            "This paragraph is long enough to be wrapped over several lines of the",
            "page, and Word has to receive it as one paragraph, so that the text can",
            "still be edited without breaking every line.",
        ];
        var body = await Body(c =>
        {
            for (int i = 0; i < lines.Length; i++) Text(c, lines[i], 72, 100 + i * 15);
            Text(c, "A second paragraph.", 72, 180);
        });
        Assert.Equal([string.Join(" ", lines), "A second paragraph."], Paragraphs(body));
    }

    [Fact]
    public async Task Bold_and_size_survive()
    {
        var body = await Body(c => { Text(c, "Heading", 72, 100, 24, bold: true); Text(c, "Plain text", 72, 150); });
        var heading = body.Descendants(W + "r").First(r => TextOf(r) == "Heading");
        Assert.NotNull(heading.Element(W + "rPr")!.Element(W + "b"));
        Assert.Equal("48", (string?)heading.Element(W + "rPr")!.Element(W + "sz")!.Attribute(W + "val"));
        Assert.Null(body.Descendants(W + "r").First(r => TextOf(r).StartsWith("Plain")).Element(W + "rPr")!.Element(W + "b"));
    }

    [Fact]
    public async Task Ruled_grid_becomes_a_table()
    {
        var body = await Body(c =>
        {
            using var pen = new SKPaint { Color = SKColors.Black, StrokeWidth = 1, IsStroke = true };
            for (int i = 0; i <= 2; i++) c.DrawLine(72, 100 + i * 30, 372, 100 + i * 30, pen);
            for (int i = 0; i <= 3; i++) c.DrawLine(72 + i * 100, 100, 72 + i * 100, 160, pen);
            for (int i = 0; i < 6; i++) Text(c, "Cell " + i, 80 + i % 3 * 100, 120 + i / 3 * 30);
        });
        var rows = Assert.Single(body.Descendants(W + "tbl")).Elements(W + "tr").ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(["Cell 0", "Cell 1", "Cell 2", "Cell 3", "Cell 4", "Cell 5"], rows.SelectMany(r => r.Elements(W + "tc")).Select(TextOf));
    }

    [Fact]
    public async Task Columns_are_read_one_after_the_other()
    {
        var body = await Body(c =>
        {
            for (int i = 0; i < 20; i++)
            {
                Text(c, $"left column, line number {i:00} of the text", 72, 100 + i * 14, 10);
                Text(c, $"right column, line number {i:00} of the text", 315, 100 + i * 14, 10);
            }
        });
        string text = string.Join(" ", Paragraphs(body));
        Assert.True(text.LastIndexOf("left column") < text.IndexOf("right column"), text);
        Assert.Contains("line number 18 of the text left column, line number 19", text);
    }

    [Fact]
    public async Task Heading_level_with_text_of_another_column_stays_in_its_own()
    {
        var body = await Body(c =>
        {
            for (int i = 0; i < 20; i++)
            {
                Text(c, $"left column, line number {i:00} of the text", 72, 100 + i * 14, 10);
                if (i == 10) Text(c, "O", 275, 100 + i * 14, 14, bold: true);
                else if (i is < 9 or > 11) Text(c, $"right column, line number {i:00} of the text", 275, 100 + i * 14, 10);
            }
        });
        Assert.Contains("O", Paragraphs(body));
        Assert.Contains("left column, line number 10 of the text", string.Join(" ", Paragraphs(body)));
    }

    [Fact]
    public async Task Arabic_is_stored_in_reading_order()
    {
        // A PDF holds the letters from left to right, the way they are seen.
        const string words = "\u0645\u0631\u062D\u0628\u0627 \u0628\u0643\u0645 \u0641\u064A \u0627\u0644\u0645\u062F\u0631\u0633\u0629";
        var body = await Body(c => Text(c, new string(words.Reverse().ToArray()), 300, 100, 14));
        var paragraph = body.Descendants(W + "p").Single(p => TextOf(p).Trim().Length > 0);
        Assert.Equal(words, TextOf(paragraph).Trim());
        Assert.NotNull(paragraph.Element(W + "pPr")!.Element(W + "bidi"));
        Assert.NotEmpty(paragraph.Descendants(W + "rtl"));
    }

    [Fact]
    public async Task Slanted_watermark_leaves_the_text_editable()
    {
        var body = await Body(c =>
        {
            c.Save();
            c.RotateDegrees(-45, 300, 400);
            Text(c, "DRAFT", 200, 400, 90);
            c.Restore();
            for (int i = 0; i < 30; i++) Text(c, $"Line {i:00} of the text that runs across the whole width of this page.", 72, 100 + i * 20);
        });
        string text = string.Join(" ", Paragraphs(body));
        for (int i = 0; i < 30; i++) Assert.Contains($"Line {i:00} of the text that runs across the whole width of this page.", text);
        Assert.NotEmpty(body.Descendants(W + "drawing"));
    }

    [Fact]
    public async Task Scanned_page_becomes_a_picture_and_says_so()
    {
        using var bmp = new SKBitmap(595, 842);
        using (var canvas = new SKCanvas(bmp)) { canvas.Clear(SKColors.White); Text(canvas, "Scanned", 72, 200, 60); }
        using var image = SKImage.FromBitmap(bmp);
        var result = await Convert(Draw(c => c.DrawImage(image, 0, 0, SKSamplingOptions.Default)));
        Assert.False(string.IsNullOrEmpty(result.Note));
        using var zip = ZipFile.OpenRead(result.OutputPath);
        Assert.Contains(zip.Entries, e => e.FullName.StartsWith("word/media/") && e.Length > 0);
    }

    [Fact]
    public async Task Empty_page_is_kept()
    {
        var result = await Convert(Draw(_ => { }));
        using var zip = ZipFile.OpenRead(result.OutputPath);
        Assert.NotNull(zip.GetEntry("word/document.xml"));
    }

    [Fact]
    public async Task Broken_pdf_leaves_nothing_behind()
    {
        File.WriteAllText(At("broken.pdf"), "%PDF-1.7 this is not a PDF");
        await Assert.ThrowsAnyAsync<Exception>(() => Convert(At("broken.pdf")));
        Assert.Single(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Password_protected_pdf_is_refused()
    {
        using (var doc = new PdfSharp.Pdf.PdfDocument())
        {
            doc.AddPage();
            doc.SecuritySettings.UserPassword = "user";
            doc.SecuritySettings.OwnerPassword = "owner";
            doc.Save(At("locked.pdf"));
        }
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => Convert(At("locked.pdf")));
        Assert.Contains("password", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(Directory.GetFileSystemEntries(_dir));
    }
}
