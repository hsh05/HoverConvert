using HoverConvert.Conversion;

namespace HoverConvert.Tests;

public class CatalogTests
{
    private static List<string> Targets(string file) =>
        ConversionCatalog.GetOptions(file).Select(o => o.TargetExt).ToList();

    [Fact]
    public void Images_offer_other_image_formats_but_not_their_own()
    {
        var t = Targets(@"C:\x\photo.png");
        Assert.Contains("jpg", t);
        Assert.Contains("webp", t);
        Assert.Contains("ico", t);
        Assert.DoesNotContain("png", t);
    }

    [Theory]
    [InlineData("photo.jpeg", "jpg")]
    [InlineData("scan.tif", "tiff")]
    public void Format_aliases_are_treated_as_the_same_format(string file, string sameFormat)
    {
        Assert.DoesNotContain(sameFormat, Targets(file));
    }

    [Fact]
    public void Pdf_offers_built_in_text_extraction()
    {
        var opts = ConversionCatalog.GetOptions("doc.pdf");
        Assert.Contains(opts, o => o.TargetExt == "txt" && o.RequiredTool == Tool.None);
        Assert.Contains(opts, o => o.TargetExt == "md" && o.RequiredTool == Tool.None);
        Assert.Contains(opts, o => o.TargetExt == "docx");
        Assert.DoesNotContain(opts, o => o.TargetExt == "pdf");
    }

    [Fact]
    public void Office_documents_convert_to_pdf_with_LibreOffice()
    {
        foreach (var f in new[] { "a.docx", "a.pptx", "a.xlsx", "a.odt" })
            Assert.Contains(ConversionCatalog.GetOptions(f), o => o.TargetExt == "pdf" && o.RequiredTool == Tool.LibreOffice);
    }

    [Fact]
    public void Pdf_and_images_convert_both_ways_and_compress_without_tools()
    {
        foreach (var t in new[] { "png", "jpg", "webp", "gif", "bmp", "tiff" })
        {
            Assert.Contains(ConversionCatalog.GetOptions("a." + t), o => o.TargetExt == "pdf" && o.RequiredTool == Tool.None);
            Assert.Contains(ConversionCatalog.GetOptions("a." + t), o => o.IsCompress);
        }
        Assert.Contains(ConversionCatalog.GetOptions("a.pdf"), o => o.IsCompress);
        Assert.DoesNotContain(ConversionCatalog.GetOptions("a.docx"), o => o.IsCompress);
        // JPG is the only image format offered for PDFs.
        Assert.Equal(new[] { "jpg" }, ConversionCatalog.GetOptions("a.pdf").Where(o => o.Category == Category.Image).Select(o => o.TargetExt));
        foreach (var ext in new[] { "pdf", "png", "jpg", "jpeg", "tif", "tiff", "md", "docx", "mkv", "txt", "html" })
            Assert.True(ConversionCatalog.GetOptions("a." + ext).Count <= 9, "The menu has number keys for nine options: " + ext);
    }

    [Fact]
    public void Mixed_selection_uses_each_files_own_converter()
    {
        var match = ConversionCatalog.Match(["a.png", "b.docx", "c.mp3"], "pdf");
        Assert.Equal(new[] { ("a.png", Tool.None), ("b.docx", Tool.LibreOffice) }, match.Select(m => (m.File, m.Option.RequiredTool)));
        Assert.Equal(2, ConversionCatalog.Match(["a.pdf", "b.jpeg", "c.docx"], ConversionOption.Compress).Count);
    }

    [Fact]
    public void Video_offers_containers_audio_and_gif()
    {
        var t = Targets("clip.mkv");
        Assert.Equal(new[] { "mp4", "webm", "mp3", "gif" }, t);
    }

    [Theory]
    [InlineData("archive.zip")]
    [InlineData("noextension")]
    [InlineData("program.exe")]
    public void Unknown_types_have_no_options(string file)
    {
        Assert.Empty(Targets(file));
    }

    [Fact]
    public void Extension_matching_ignores_case()
    {
        Assert.Equal(Targets("a.png"), Targets("A.PNG"));
    }
}
