#pragma warning disable xUnit1051 // these conversions are short; no need to pass the test's token
using System.IO;
using System.Windows.Media.Imaging;
using HoverConvert.Conversion;
using SkiaSharp;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using PigPdf = UglyToad.PdfPig.PdfDocument;
using PdfPoint = UglyToad.PdfPig.Core.PdfPoint;

namespace HoverConvert.Tests;

/// <summary>PDF to images, images to PDF, and compressing either.</summary>
public sealed class PdfImageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "HoverConvertTests_" + Guid.NewGuid().ToString("N"));

    public PdfImageTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string At(string name) => Path.Combine(_dir, name);

    private static Task<ConversionOutcome> Convert(string source, string target, CancellationToken ct = default) =>
        Converter.ConvertAsync(source, ConversionCatalog.GetOptions(source).Single(o => o.TargetExt == target), ct);

    private static Task<ConversionOutcome> Compress(string source) => Convert(source, ConversionOption.Compress);

    private static SKBitmap Decode(string path) =>
        SKBitmap.Decode(path) ?? throw new InvalidDataException("Can't decode " + path);

    private static (int, int) ImageSize(string path)
    {
        if (path.EndsWith(".webp")) { using var b = Decode(path); return (b.Width, b.Height); }
        using var fs = File.OpenRead(path);
        var f = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        return (f.PixelWidth, f.PixelHeight);
    }

    /// <summary>Photo-like: gradients plus noise.</summary>
    private static SKBitmap Photo(int w, int h)
    {
        var rnd = new Random(1);
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            bmp.SetPixel(x, y, new SKColor((byte)(x * 200 / w + rnd.Next(25)), (byte)(y * 200 / h + rnd.Next(25)), (byte)rnd.Next(60, 90)));
        return bmp;
    }

    private static byte[] Encode(SKBitmap bmp, SKEncodedImageFormat f, int q)
    {
        using var data = bmp.Encode(f, q);
        return data.ToArray();
    }

    /// <summary>64x40 PNG: left half opaque red, right half fully transparent.</summary>
    private string MakePng()
    {
        using var bmp = new SKBitmap(new SKImageInfo(64, 40, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        for (int y = 0; y < 40; y++)
        for (int x = 0; x < 64; x++)
            bmp.SetPixel(x, y, x < 32 ? new SKColor(255, 0, 0, 255) : new SKColor(0, 0, 0, 0));
        File.WriteAllBytes(At("sample.png"), Encode(bmp, SKEncodedImageFormat.Png, 100));
        return At("sample.png");
    }

    private string MakePdf(string name, int pages, byte[]? jpeg = null)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (int i = 1; i <= pages; i++)
        {
            var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            page.AddText($"Page number {i}", 40, new PdfPoint(50, 700), font);
            if (jpeg != null) page.AddJpeg(jpeg, new UglyToad.PdfPig.Core.PdfRectangle(50, 100, 550, 500));
        }
        File.WriteAllBytes(At(name), builder.Build());
        return At(name);
    }

    // ---------------- PDF -> images ----------------

    [Fact]
    public async Task Single_page_pdf_becomes_one_jpg()
    {
        var result = await Convert(MakePdf("single.pdf", 1), "jpg");
        Assert.Equal(At("single.jpg"), result.OutputPath);
        var (w, h) = ImageSize(result.OutputPath);
        Assert.InRange(w, 1640, 1670);   // A4 at 200 DPI
        Assert.InRange(h, 2325, 2350);

        using var bmp = Decode(result.OutputPath);
        Assert.True(bmp.GetPixel(5, 5).Red > 240, $"Background is {bmp.GetPixel(5, 5)}");
        bool ink = Enumerable.Range(0, w / 2).Any(x => Enumerable.Range(0, h / 4).Any(y => bmp.GetPixel(x, y).Red < 80));
        Assert.True(ink, "No text was rendered.");
    }

    [Fact]
    public async Task Multi_page_pdf_becomes_a_folder_and_never_reuses_one()
    {
        string pdf = MakePdf("doc.pdf", 2);
        var first = await Convert(pdf, "jpg");
        var second = await Convert(pdf, "jpg");
        Assert.Equal(At("doc (JPG)"), first.OutputPath);
        Assert.Equal(At("doc (JPG) (1)"), second.OutputPath);
        Assert.Equal(new[] { "doc - 01.jpg", "doc - 02.jpg" }, Directory.GetFiles(first.OutputPath).Select(Path.GetFileName).Order());
        Assert.False(File.Exists(At("doc.jpg")));
    }

    [Fact]
    public async Task Broken_or_cancelled_pdf_leaves_nothing_behind()
    {
        File.WriteAllText(At("bad.pdf"), "not a pdf");
        string pdf = MakePdf("doc.pdf", 2);
        await Assert.ThrowsAsync<InvalidDataException>(() => Convert(At("bad.pdf"), "jpg"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Compress(At("bad.pdf")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Convert(pdf, "jpg", new CancellationToken(true)));

        Assert.Empty(Directory.GetDirectories(_dir));
        Assert.Equal(new[] { "bad.pdf", "doc.pdf" }, Directory.GetFiles(_dir).Select(Path.GetFileName).Order());
    }

    // ---------------- images -> PDF ----------------

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("webp")]
    [InlineData("gif")]
    [InlineData("bmp")]
    [InlineData("tiff")]
    public async Task Every_image_format_converts_to_pdf(string format)
    {
        string source = MakePng();
        if (format != "png") source = (await Convert(source, format)).OutputPath;
        var result = await Convert(source, "pdf");

        using (var pdf = PigPdf.Open(result.OutputPath))
        {
            Assert.Equal(1, pdf.NumberOfPages);
            Assert.InRange(pdf.GetPage(1).Width, 47, 49);    // 64 px at 96 DPI
            Assert.InRange(pdf.GetPage(1).Height, 29, 31);
        }

        // Render it back: left half red, the transparent right half shows the white page.
        using var bmp = Decode((await Convert(result.OutputPath, "jpg")).OutputPath);
        var left = bmp.GetPixel(bmp.Width / 4, bmp.Height / 2);
        var right = bmp.GetPixel(bmp.Width * 3 / 4, bmp.Height / 2);
        Assert.True(left.Red > 200 && left.Green < 70, $"Left is {left}");
        Assert.True(right.Red > 230 && right.Green > 230, $"Right is {right}");
    }

    [Fact]
    public async Task Multi_page_tiff_becomes_a_multi_page_pdf()
    {
        var encoder = new TiffBitmapEncoder();
        foreach (int size in new[] { 40, 80, 120 })
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(size, size, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, new byte[size * size * 4], size * 4)));
        using (var fs = File.Create(At("scan.tif"))) encoder.Save(fs);

        var result = await Convert(At("scan.tif"), "pdf");
        using var pdf = PigPdf.Open(result.OutputPath);
        Assert.Equal(new[] { 30, 60, 90 }, pdf.GetPages().Select(p => (int)Math.Round(p.Width)));
    }

    [Fact]
    public async Task Jpeg_stays_compact_in_a_pdf_and_fits_a4()
    {
        using var bmp = Photo(1600, 1000);
        File.WriteAllBytes(At("photo.jpg"), Encode(bmp, SKEncodedImageFormat.Jpeg, 92));
        var result = await Convert(At("photo.jpg"), "pdf");
        long before = new FileInfo(At("photo.jpg")).Length, after = new FileInfo(result.OutputPath).Length;
        Assert.True(after < before * 1.5, $"{before} -> {after}");
        using var pdf = PigPdf.Open(result.OutputPath);
        Assert.InRange(pdf.GetPage(1).Width, 841, 843);
    }

    // ---------------- compressing ----------------

    [Theory]
    [InlineData("a.jpg", 100)]
    [InlineData("a.jpeg", 100)]
    [InlineData("a.JPG", 100)]
    [InlineData("a.webp", 95)]
    [InlineData("a.png", 100)]
    public async Task Compressing_keeps_extension_size_and_colors(string name, int quality)
    {
        using var bmp = Photo(600, 400);
        var format = name.EndsWith("png") ? SKEncodedImageFormat.Png : name.EndsWith("webp") ? SKEncodedImageFormat.Webp : SKEncodedImageFormat.Jpeg;
        byte[] original = Encode(bmp, format, quality);
        File.WriteAllBytes(At(name), original);

        var result = await Compress(At(name));
        Assert.Equal(At("a (compressed)" + Path.GetExtension(name)), result.OutputPath);
        Assert.True(new FileInfo(result.OutputPath).Length < original.Length);
        Assert.Contains("smaller", result.Note);
        Assert.Equal(original, File.ReadAllBytes(At(name)));

        using var after = Decode(result.OutputPath);
        Assert.Equal((600, 400), (after.Width, after.Height));
        foreach (var (x, y) in new[] { (50, 50), (300, 200), (550, 350) })
            Assert.True(AverageDifference(bmp, after, x, y) < 12, $"Colors differ at {x},{y}");
    }

    private static double AverageDifference(SKBitmap a, SKBitmap b, int cx, int cy)
    {
        double Mean(SKBitmap m, Func<SKColor, byte> c) =>
            Enumerable.Range(-8, 17).SelectMany(dx => Enumerable.Range(-8, 17).Select(dy => (double)c(m.GetPixel(cx + dx, cy + dy)))).Average();
        return new Func<SKColor, byte>[] { c => c.Red, c => c.Green, c => c.Blue }.Max(c => Math.Abs(Mean(a, c) - Mean(b, c)));
    }

    [Theory]
    [InlineData("bmp")]
    [InlineData("gif")]
    [InlineData("tiff")]
    public async Task Other_image_formats_compress_too(string format)
    {
        using var bmp = Photo(300, 200);
        File.WriteAllBytes(At("p.png"), Encode(bmp, SKEncodedImageFormat.Png, 100));
        string source;
        if (format == "tiff")
        {
            source = At("p.tiff");
            var enc = new TiffBitmapEncoder { Compression = TiffCompressOption.None };
            using (var s = File.OpenRead(At("p.png"))) 
                for (int i = 0; i < 2; i++)
                {
                    s.Position = 0;
                    enc.Frames.Add(BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
                }
            using var o = File.Create(source);
            enc.Save(o);
        }
        else source = (await Convert(At("p.png"), format)).OutputPath;

        var result = await Compress(source);
        Assert.Equal((300, 200), ImageSize(result.OutputPath));
        using var fs = File.OpenRead(result.OutputPath);
        var frames = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        Assert.Equal(format == "tiff" ? 2 : 1, frames.Count);
    }

    [Fact]
    public async Task Compressing_png_keeps_soft_transparency()
    {
        using var bmp = new SKBitmap(new SKImageInfo(256, 64, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        for (int y = 0; y < 64; y++)
        for (int x = 0; x < 256; x++)
            bmp.SetPixel(x, y, new SKColor(200, 30, 60, (byte)x));
        // Stored uncompressed, so there is something to gain.
        using var pix = bmp.PeekPixels();
        using (var data = pix!.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.NoFilters, 0)))
            File.WriteAllBytes(At("soft.png"), data!.ToArray());

        using var after = Decode((await Compress(At("soft.png"))).OutputPath);
        Assert.Equal(new byte[] { 0, 64, 128, 255 }, new[] { 0, 64, 128, 255 }.Select(x => after.GetPixel(x, 10).Alpha));
    }

    [Fact]
    public async Task Already_compact_file_is_left_alone()
    {
        using var bmp = Photo(300, 200);
        File.WriteAllBytes(At("tiny.jpg"), Encode(bmp, SKEncodedImageFormat.Jpeg, 40));
        await Assert.ThrowsAsync<NotSmallerException>(() => Compress(At("tiny.jpg")));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Compressing_a_pdf_shrinks_pictures_and_keeps_text()
    {
        using var bmp = Photo(2600, 2000);
        string pdf = MakePdf("report.pdf", 2, Encode(bmp, SKEncodedImageFormat.Jpeg, 98));
        byte[] original = File.ReadAllBytes(pdf);

        var result = await Compress(pdf);
        Assert.Equal(At("report (compressed).pdf"), result.OutputPath);
        Assert.True(new FileInfo(result.OutputPath).Length < original.Length * 0.6, result.Note);
        Assert.Equal(original, File.ReadAllBytes(pdf));

        using (var before = PigPdf.Open(pdf))
        using (var after = PigPdf.Open(result.OutputPath))
            Assert.Equal(before.GetPages().Select(p => p.Text), after.GetPages().Select(p => p.Text));

        // It must also look the same when rendered.
        string a = (await Convert(pdf, "jpg")).OutputPath, b = (await Convert(result.OutputPath, "jpg")).OutputPath;
        foreach (int page in new[] { 1, 2 })
        {
            using var x = Decode(Path.Combine(a, $"report - 0{page}.jpg"));
            using var y = Decode(Path.Combine(b, $"report (compressed) - 0{page}.jpg"));
            foreach (var (cx, cy) in new[] { (300, 1200), (800, 1500), (1400, 1900), (300, 380) })
                Assert.True(AverageDifference(x, y, cx, cy) < 8, $"Page {page} differs at {cx},{cy}");
        }
    }

    [Fact]
    public async Task Compressing_a_pdf_with_lossless_transparent_picture_keeps_its_look()
    {
        using var bmp = Photo(900, 600);
        using var soft = new SKBitmap(new SKImageInfo(900, 600, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        for (int y = 0; y < 600; y++)
        for (int x = 0; x < 900; x++)
            soft.SetPixel(x, y, bmp.GetPixel(x, y).WithAlpha((byte)(x < 450 ? 255 : 60)));
        File.WriteAllBytes(At("soft.png"), Encode(soft, SKEncodedImageFormat.Png, 100));
        string pdf = (await Convert(At("soft.png"), "pdf")).OutputPath;

        var result = await Compress(pdf);
        Assert.True(new FileInfo(result.OutputPath).Length < new FileInfo(pdf).Length * 0.8, result.Note);
        using var a = Decode((await Convert(pdf, "jpg")).OutputPath);
        using var b = Decode((await Convert(result.OutputPath, "jpg")).OutputPath);
        foreach (double fx in new[] { 0.2, 0.8 })
            Assert.True(AverageDifference(a, b, (int)(a.Width * fx), a.Height / 2) < 8, $"Differs at {fx}");
    }

    [Fact]
    public async Task Text_only_pdf_is_left_alone_or_stays_readable()
    {
        string pdf = MakePdf("text.pdf", 3);
        try { await Compress(pdf); }
        catch (NotSmallerException) { Assert.False(File.Exists(At("text (compressed).pdf"))); }
    }

    [Fact]
    public async Task Signed_pdf_is_refused()
    {
        using (var doc = new PdfSharp.Pdf.PdfDocument())
        {
            doc.AddPage();
            var form = new PdfSharp.Pdf.PdfDictionary(doc);
            form.Elements.SetInteger("/SigFlags", 3);
            form.Elements["/Fields"] = new PdfSharp.Pdf.PdfArray(doc);
            doc.Internals.Catalog.Elements["/AcroForm"] = form;
            doc.Save(At("signed.pdf"));
        }
        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => Compress(At("signed.pdf")));
        Assert.Contains("signed", ex.Message);
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Compressing_gif_keeps_transparency()
    {
        using var bmp = Photo(300, 200);
        using var cut = new SKBitmap(new SKImageInfo(300, 200, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        for (int y = 0; y < 200; y++)
        for (int x = 0; x < 300; x++)
            cut.SetPixel(x, y, x < 150 ? bmp.GetPixel(x, y) : new SKColor(0, 0, 0, 0));
        File.WriteAllBytes(At("cut.png"), Encode(cut, SKEncodedImageFormat.Png, 100));
        string gif = (await Convert(At("cut.png"), "gif")).OutputPath;
        using var after = Decode((await Compress(gif)).OutputPath);
        Assert.Equal(255, after.GetPixel(20, 100).Alpha);
        Assert.Equal(0, after.GetPixel(250, 100).Alpha);
        Assert.Equal(0, after.GetPixel(299, 199).Alpha);
    }

    [Fact]
    public async Task Animated_gif_is_refused()
    {
        var enc = new GifBitmapEncoder();
        for (int i = 0; i < 2; i++)
            enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(20, 20, 96, 96, System.Windows.Media.PixelFormats.Bgr32,
                null, Enumerable.Repeat((byte)(i * 200), 1600).ToArray(), 80)));
        using (var fs = File.Create(At("a.gif"))) enc.Save(fs);
        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => Compress(At("a.gif")));
        Assert.Contains("animation", ex.Message);
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Cmyk_pictures_in_a_pdf_are_not_touched()
    {
        var rnd = new Random(2);
        byte[] pixels = new byte[200 * 200 * 4];
        rnd.NextBytes(pixels);
        using (var doc = new PdfSharp.Pdf.PdfDocument())
        {
            doc.AddPage();
            var img = new PdfSharp.Pdf.PdfDictionary(doc);
            img.Elements.SetName("/Type", "/XObject");
            img.Elements.SetName("/Subtype", "/Image");
            img.Elements.SetName("/ColorSpace", "/DeviceCMYK");
            img.Elements.SetInteger("/Width", 200);
            img.Elements.SetInteger("/Height", 200);
            img.Elements.SetInteger("/BitsPerComponent", 8);
            img.CreateStream(pixels);
            doc.Internals.AddObject(img);
            doc.Internals.Catalog.Elements["/KeepAlive"] = img.Reference!;
            doc.Save(At("cmyk.pdf"));
        }
        byte[] output;
        try { output = File.ReadAllBytes((await Compress(At("cmyk.pdf"))).OutputPath); }
        catch (NotSmallerException) { return; }
        using var after = PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(output), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        var image = after.Internals.GetAllObjects().OfType<PdfSharp.Pdf.PdfDictionary>().Single(d => d.Elements.GetName("/Subtype") == "/Image");
        Assert.Equal(pixels, image.Stream!.UnfilteredValue);
    }

    [Theory]
    [InlineData("")]
    [InlineData("user")]
    public async Task Protected_pdf_is_refused(string userPassword)
    {
        using (var doc = new PdfSharp.Pdf.PdfDocument())
        {
            doc.AddPage();
            if (userPassword.Length > 0) doc.SecuritySettings.UserPassword = userPassword;
            doc.SecuritySettings.OwnerPassword = "owner";
            doc.Save(At("locked.pdf"));
        }
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => Compress(At("locked.pdf")));
        Assert.Contains("password", ex.Message);
        Assert.Single(Directory.GetFiles(_dir));
    }
}
