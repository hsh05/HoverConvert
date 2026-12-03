#pragma warning disable xUnit1051 // these conversions are short; no need to pass the test's token
using System.IO;
using HoverConvert.Conversion;
using SkiaSharp;
using PigPdf = UglyToad.PdfPig.PdfDocument;

namespace HoverConvert.Tests;

/// <summary>Markdown to PDF, printed by Microsoft Edge.</summary>
public sealed class MarkdownToPdfTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "HoverConvertTests_" + Guid.NewGuid().ToString("N"));

    public MarkdownToPdfTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string At(string name) => Path.Combine(_dir, name);

    private static Task<ConversionOutcome> Convert(string source) =>
        Converter.ConvertAsync(source, ConversionCatalog.GetOptions(source).Single(o => o.TargetExt == "pdf"), default);

    [Fact]
    public void Markdown_offers_pdf_through_edge()
    {
        foreach (var name in new[] { "notes.md", "notes.markdown" })
            Assert.Contains(ConversionCatalog.GetOptions(name), o => o.TargetExt == "pdf" && o.RequiredTool == Tool.Edge);
    }

    [Fact]
    public async Task Markdown_becomes_a_pdf_with_its_text_and_pictures()
    {
        Assert.SkipUnless(Tools.Find(Tool.Edge) != null, "Microsoft Edge is not installed.");
        Directory.CreateDirectory(At("pics"));
        using (var bmp = new SKBitmap(200, 100))
        {
            using (var canvas = new SKCanvas(bmp)) canvas.Clear(SKColors.Red);
            using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(At("pics/red dot.png"), png.ToArray());
        }
        File.WriteAllText(At("notes.md"), """
            ---
            title: hidden front matter
            ---
            # Release notes

            Some **bold** text and a [link](https://example.com).

            | Name | Value |
            |------|-------|
            | Alpha | 42 |

            - [x] done
            - [ ] open

            ```
            var answer = 42;
            ```

            مرحبا بكم في المدرسة

            ![red](pics/red%20dot.png)

            <script>document.body.innerHTML = "SCRIPT RAN";</script>
            """);

        var result = await Convert(At("notes.md"));

        Assert.Equal(At("notes.pdf"), result.OutputPath);
        using var pdf = PigPdf.Open(result.OutputPath);
        string text = string.Join("\n", pdf.GetPages().Select(p => p.Text));
        foreach (var part in new[] { "Release notes", "bold", "Alpha", "42", "var answer", "done" })
            Assert.Contains(part, text);
        Assert.DoesNotContain("SCRIPT RAN", text);
        Assert.DoesNotContain("hidden front matter", text);
        Assert.Contains(pdf.GetPages(), p => p.GetImages().Any());
        Assert.Contains(pdf.GetPages(), p => p.Letters.Any(l => l.Value is "م" or "ب" or "ﻣ" or "ﺑ" or "ﻢ"));
    }

    [Fact]
    public async Task Empty_markdown_still_gives_a_pdf()
    {
        Assert.SkipUnless(Tools.Find(Tool.Edge) != null, "Microsoft Edge is not installed.");
        File.WriteAllText(At("empty.md"), "");
        var result = await Convert(At("empty.md"));
        using var pdf = PigPdf.Open(result.OutputPath);
        Assert.Equal(1, pdf.NumberOfPages);
        Assert.Single(Directory.GetFiles(_dir, "*.pdf"));
    }
}
