using System.IO;
using SkiaSharp;
using UglyToad.PdfPig;

namespace HoverConvert.Conversion;

/// <summary>Rebuilds a PDF as a Word document of ordinary, editable paragraphs, lists, tables and columns.</summary>
public static class PdfToWord
{
    /// <summary>Returns a note if some pages could only be kept as pictures.</summary>
    public static async Task<string?> ConvertAsync(string src, string dest, CancellationToken ct)
    {
        byte[] data = await File.ReadAllBytesAsync(src, ct);
        using var renderer = await PdfRenderer.OpenAsync(data, ct);   // also reports damaged and protected files
        var pages = new List<PageLayout>();
        using var fonts = new FontMatcher();
        using (var pdf = PdfDocument.Open(data))
            for (int n = 1; n <= pdf.NumberOfPages; n++)
            {
                ct.ThrowIfCancellationRequested();
                pages.Add(PdfLayout.Analyze(pdf.GetPage(n), fonts));
            }
        if (pages.Count == 0) throw new InvalidDataException("This PDF has no pages.");

        try
        {
            using var doc = new DocxWriter(dest);
            for (int i = 0; i < pages.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var page = pages[i];
                if (!page.HasText && page.Pictures.Count + page.Shapes.Count > 0)
                {
                    page.Shapes.Clear();
                    page.Blocks.Clear();
                    page.Watermark.Clear();
                    page.Backdrop.Clear();
                    page.Pictures = [new PagePicture(new Box(0, 0, page.Width, page.Height), null)];
                }
                using var rendered = page.Watermark.Count + page.Backdrop.Count > 0 || page.Pictures.Any(p => p.Data == null)
                    ? SKBitmap.Decode(await renderer.RenderAsync((uint)i, ct)) : null;
                if (page.Watermark.Count + page.Backdrop.Count > 0) page.Pictures.Insert(0, Watermark(rendered!, page, fonts));
                doc.AddPage(page, i == pages.Count - 1, box => Crop(rendered!, box, page));
            }
        }
        catch
        {
            try { File.Delete(dest); } catch { }
            throw;
        }

        int pictures = pages.Count(p => !p.HasText && p.Pictures.Count > 0);
        return pictures == 0 ? null
            : pictures == pages.Count ? "This PDF has no text (probably a scan), so its pages were added as pictures."
            : $"{pictures} of {pages.Count} pages have no text and were added as pictures.";
    }

    /// <summary>Redraws slanted letters and drawings without the text on top of them, in the color they have on the page.</summary>
    private static PagePicture Watermark(SKBitmap rendered, PageLayout page, FontMatcher fonts)
    {
        var area = page.Watermark.Select(l => l.Box).Concat(page.Backdrop.Select(b => b.Box)).Aggregate((a, b) => a.Union(b)).Grow(4).Clip(new Box(0, 0, page.Width, page.Height));
        double scale = rendered.Width / page.Width;
        using var bitmap = new SKBitmap(Math.Max(1, (int)(area.W * scale)), Math.Max(1, (int)(area.H * scale)), SKColorType.Rgba8888, SKAlphaType.Premul);
        Draw(SKColors.Black, SKColors.Black);
        var colors = new Dictionary<SKColor, int>();
        int x0 = (int)(area.X0 * scale), y0 = (int)(area.Y0 * scale);
        for (int y = 0; y < bitmap.Height && y0 + y < rendered.Height; y += 2)
            for (int x = 0; x < bitmap.Width && x0 + x < rendered.Width; x += 2)
                if (bitmap.GetPixel(x, y).Alpha == 255 && rendered.GetPixel(x0 + x, y0 + y) is var c && (c.Red < 250 || c.Green < 250 || c.Blue < 250))
                    colors[c] = colors.GetValueOrDefault(c) + 1;
        // A watermark is usually see-through, so its color must be taken from the page. Several colors are used as they are.
        SKColor? seen = colors.Count > 0 && page.Backdrop.Select(b => b.Color).Distinct().Count() <= 1 ? colors.MaxBy(c => c.Value).Key : null;
        Draw(seen, seen);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return new PagePicture(area, png.ToArray());

        void Draw(SKColor? letters, SKColor? shapes)
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Transparent);
            using var paint = new SKPaint { IsAntialias = true };
            canvas.Save();
            canvas.Scale((float)scale);
            canvas.Translate((float)-area.X0, (float)-area.Y0);
            // Holes in letters are subpaths of their own, so equal colors are drawn together.
            foreach (var group in page.Backdrop.GroupBy(b => b.Color))
            {
                using var path = SKPath.ParseSvgPathData(string.Concat(group.Select(b => b.Path)));
                if (path == null) continue;
                paint.Color = shapes ?? SKColor.Parse(group.Key);
                canvas.DrawPath(path, paint);
            }
            canvas.Restore();
            foreach (var l in page.Watermark)
            {
                double own = fonts.Width(l.Style, l.Text);
                if (own <= 0) continue;
                paint.Color = letters ?? SKColor.Parse(l.Style.Color);
                canvas.Save();
                canvas.Scale((float)scale);
                canvas.Translate((float)(l.X - area.X0), (float)(l.Y - area.Y0));
                canvas.RotateDegrees((float)l.Angle);
                canvas.Scale((float)(l.Width / own * l.Style.Size / 1000), (float)(l.Style.Size / 1000));   // the font is 1000 units big
                canvas.DrawText(l.Text, 0, 0, SKTextAlign.Left, fonts.Font(l.Style), paint);
                canvas.Restore();
            }
        }
    }

    private static byte[] Crop(SKBitmap page, Box box, PageLayout layout)
    {
        double sx = page.Width / layout.Width, sy = page.Height / layout.Height;
        int x = Math.Clamp((int)(box.X0 * sx), 0, page.Width - 1), y = Math.Clamp((int)(box.Y0 * sy), 0, page.Height - 1);
        int w = Math.Clamp((int)Math.Ceiling(box.W * sx), 1, page.Width - x), h = Math.Clamp((int)Math.Ceiling(box.H * sy), 1, page.Height - y);
        using var part = new SKBitmap();
        page.ExtractSubset(part, new SKRectI(x, y, x + w, y + h));
        bool big = (long)w * h > 1_500_000;
        using var encoded = part.Encode(big ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, big ? 88 : 100);
        return encoded.ToArray();
    }
}
