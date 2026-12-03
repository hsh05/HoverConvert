using System.IO;

namespace HoverConvert.Tests;

public class LicensesTests
{
    [Fact]
    public void Notices_for_every_bundled_component_are_embedded()
    {
        using var reader = new StreamReader(Licenses.OpenNotices());
        string text = reader.ReadToEnd();
        foreach (var part in new[]
                 {
                     "SkiaSharp 4.157.0", "Xamarin, Inc.", "PdfPig 0.1.16", "Apache License", "Adobe Glyph List",
                     ".NET runtime - third-party notices", "Windows Desktop runtime", ".NET Library License",
                     "PDFsharp 6.2.4", "empira Software", "Microsoft.Extensions.Logging.Abstractions 8.0.3", "C#/WinRT", "Microsoft.Windows.SDK.NET", "Markdig 1.6.0", "Alexandre Mutel"
                 })
            Assert.Contains(part, text);
    }
}
