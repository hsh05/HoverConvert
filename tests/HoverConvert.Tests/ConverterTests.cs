using System.IO;
using System.Windows.Media.Imaging;
using HoverConvert.Conversion;
using SkiaSharp;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace HoverConvert.Tests;

public sealed class ConverterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "HoverConvertTests_" + Guid.NewGuid().ToString("N"));

    public ConverterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static ConversionOption Opt(string source, string target) =>
        ConversionCatalog.GetOptions(source).Single(o => o.TargetExt == target);

    private static Task<ConversionOutcome> Convert(string source, string target) =>
        Converter.ConvertAsync(source, Opt(source, target), CancellationToken.None);

    /// <summary>64x40 PNG: left half opaque red, right half fully transparent.</summary>
    private string MakePng(string name = "sample.png")
    {
        using var bmp = new SKBitmap(new SKImageInfo(64, 40, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        for (int y = 0; y < 40; y++)
        for (int x = 0; x < 64; x++)
            bmp.SetPixel(x, y, x < 32 ? new SKColor(255, 0, 0, 255) : new SKColor(0, 0, 0, 0));
        string path = Path.Combine(_dir, name);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static (int w, int h) ImageSize(string path)
    {
        // Windows Server (GitHub's runners) has no WIC codec for WebP.
        if (path.EndsWith(".webp"))
        {
            using var bmp = SKBitmap.Decode(path);
            Assert.NotNull(bmp);
            return (bmp.Width, bmp.Height);
        }

        using var fs = File.OpenRead(path);
        var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("webp")]
    [InlineData("gif")]
    [InlineData("bmp")]
    [InlineData("tiff")]
    public async Task Png_converts_to_every_image_format(string target)
    {
        var result = await Convert(MakePng(), target);

        Assert.Equal(Path.Combine(_dir, "sample." + target), result.OutputPath);
        Assert.True(new FileInfo(result.OutputPath).Length > 0);
        Assert.Equal((64, 40), ImageSize(result.OutputPath));
    }

    [Fact]
    public async Task Webp_output_is_real_webp()
    {
        var result = await Convert(MakePng(), "webp");
        byte[] head = File.ReadAllBytes(result.OutputPath)[..12];
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(head, 0, 4));
        Assert.Equal("WEBP", System.Text.Encoding.ASCII.GetString(head, 8, 4));
    }

    [Fact]
    public async Task Transparent_areas_become_white_in_jpg()
    {
        var result = await Convert(MakePng(), "jpg");
        using var bmp = SKBitmap.Decode(result.OutputPath);
        var c = bmp.GetPixel(60, 20);
        Assert.True(c.Red > 240 && c.Green > 240 && c.Blue > 240, $"Expected white, got {c}");
        var left = bmp.GetPixel(4, 20);
        Assert.True(left.Red > 200 && left.Green < 60, $"Expected red, got {left}");
    }

    [Fact]
    public async Task Ico_contains_square_sizes_up_to_the_source_size()
    {
        var result = await Convert(MakePng(), "ico");
        byte[] ico = File.ReadAllBytes(result.OutputPath);
        Assert.Equal(1, BitConverter.ToUInt16(ico, 2));            // type: icon
        int count = BitConverter.ToUInt16(ico, 4);
        var sizes = Enumerable.Range(0, count).Select(i => (int)ico[6 + 16 * i]).ToList();
        Assert.Equal(new[] { 16, 24, 32, 48, 64 }, sizes);
    }

    [Fact]
    public async Task Existing_output_is_never_overwritten()
    {
        string png = MakePng();
        var first = await Convert(png, "jpg");
        var second = await Convert(png, "jpg");
        Assert.Equal(Path.Combine(_dir, "sample.jpg"), first.OutputPath);
        Assert.Equal(Path.Combine(_dir, "sample (1).jpg"), second.OutputPath);
    }

    [Fact]
    public async Task Failed_conversion_leaves_no_empty_file_behind()
    {
        string bogus = Path.Combine(_dir, "broken.png");
        File.WriteAllText(bogus, "this is not an image");
        await Assert.ThrowsAnyAsync<Exception>(() => Convert(bogus, "jpg"));
        Assert.False(File.Exists(Path.Combine(_dir, "broken.jpg")));
    }

    private string MakePdf()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        page.AddText("Hello HoverConvert", 14, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4)
               .AddText("Second page", 14, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        string path = Path.Combine(_dir, "doc.pdf");
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    [Fact]
    public async Task Pdf_text_is_extracted_to_txt()
    {
        var result = await Convert(MakePdf(), "txt");
        string text = File.ReadAllText(result.OutputPath);
        Assert.Contains("Hello HoverConvert", text);
        Assert.Contains("Second page", text);
    }

    [Fact]
    public async Task Pdf_to_markdown_separates_pages()
    {
        var result = await Convert(MakePdf(), "md");
        Assert.Contains("---", File.ReadAllText(result.OutputPath));
    }

    [Fact]
    public async Task Pdf_converts_to_a_valid_docx()
    {
        var result = await Convert(MakePdf(), "docx");
        using var zip = System.IO.Compression.ZipFile.OpenRead(result.OutputPath);
        Assert.NotNull(zip.GetEntry("word/document.xml"));
    }

    [Fact]
    public async Task Text_converts_to_pdf_with_LibreOffice()
    {
        Assert.SkipUnless(Tools.Find(Tool.LibreOffice) != null, "LibreOffice is not installed.");
        string txt = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(txt, "Some notes for LibreOffice.");

        var result = await Convert(txt, "pdf");
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(result.OutputPath)[..4]));
    }

    [Fact]
    public async Task Missing_tool_is_reported_clearly()
    {
        Assert.SkipWhen(Tools.Find(Tool.Ffmpeg) != null, "FFmpeg is installed.");
        string wav = Path.Combine(_dir, "a.wav");
        File.WriteAllBytes(wav, new byte[64]);
        var ex = await Assert.ThrowsAsync<ToolMissingException>(() => Convert(wav, "mp3"));
        Assert.Equal(Tool.Ffmpeg, ex.Tool);
        Assert.False(File.Exists(Path.Combine(_dir, "a.mp3")));
    }
}
