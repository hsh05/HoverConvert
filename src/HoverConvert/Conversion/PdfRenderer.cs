using System.IO;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace HoverConvert.Conversion;

/// <summary>Renders PDF pages with the renderer built into Windows, so nothing has to be installed.</summary>
public static class PdfRenderer
{
    private const double Dpi = 200;
    private const double MaxSide = 8000;   // keeps poster-sized pages from exhausting memory

    /// <summary>One page becomes "name.ext"; several pages go into a new "name (EXT)" folder as "name - 01.ext", ...</summary>
    public static async Task<ConversionOutcome> ToImagesAsync(string src, string ext, Func<string> reserveFile, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var file = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var input = file.AsRandomAccessStream();
        var pdf = await Load(input, ct);
        if (pdf.PageCount == 0) throw new InvalidDataException("This PDF has no pages.");

        if (pdf.PageCount == 1)
        {
            string dest = reserveFile();
            try { await RenderPage(pdf, 0, dest, ext, ct); }
            catch { TryDelete(dest); throw; }
            return new ConversionOutcome(dest);
        }

        string name = Path.GetFileNameWithoutExtension(src);
        string dir = CreateFolder(Path.GetDirectoryName(src) ?? ".", $"{name} ({ext.ToUpperInvariant()})");
        var written = new List<string>();
        try
        {
            int digits = Math.Max(2, pdf.PageCount.ToString().Length);
            for (uint i = 0; i < pdf.PageCount; i++)
            {
                string dest = Path.Combine(dir, $"{name} - {(i + 1).ToString("D" + digits)}.{ext}");
                written.Add(dest);
                await RenderPage(pdf, i, dest, ext, ct);
            }
        }
        catch
        {
            // Remove only what this job wrote, and the folder only if nothing else is in it.
            written.ForEach(TryDelete);
            try { Directory.Delete(dir); } catch { }
            throw;
        }
        return new ConversionOutcome(dir, $"{pdf.PageCount} pages saved as separate images.");
    }

    private static async Task<PdfDocument> Load(IRandomAccessStream input, CancellationToken ct)
    {
        try { return await PdfDocument.LoadFromStreamAsync(input).AsTask(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            const int wrongPassword = unchecked((int)0x8007052B);
            throw new InvalidDataException(ex.HResult == wrongPassword
                ? "This PDF is password-protected."
                : "This PDF couldn't be read. It may be damaged.", ex);
        }
    }

    /// <summary>A PDF in memory whose pages can be rendered to PNG one by one.</summary>
    internal sealed class Session(IRandomAccessStream stream, PdfDocument pdf) : IDisposable
    {
        public Task<byte[]> RenderAsync(uint page, CancellationToken ct) => RenderPng(pdf, page, ct);
        public void Dispose() => stream.Dispose();
    }

    internal static async Task<Session> OpenAsync(byte[] data, CancellationToken ct)
    {
        var stream = new MemoryStream(data).AsRandomAccessStream();
        try { return new Session(stream, await Load(stream, ct)); }
        catch { stream.Dispose(); throw; }
    }

    private static async Task RenderPage(PdfDocument pdf, uint index, string dest, string ext, CancellationToken ct) =>
        ImageConverter.Convert(await RenderPng(pdf, index, ct), dest, ext);

    private static async Task<byte[]> RenderPng(PdfDocument pdf, uint index, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var page = pdf.GetPage(index);
        double scale = Math.Min(Dpi / 96, MaxSide / Math.Max(page.Size.Width, page.Size.Height)); // Size is in 1/96 inch
        var options = new PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * scale)),
            DestinationHeight = (uint)Math.Max(1, Math.Round(page.Size.Height * scale)),
            IsIgnoringHighContrast = true
        };
        using var output = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(output, options).AsTask(ct);

        output.Seek(0);
        using var png = new MemoryStream();
        await output.AsStreamForRead().CopyToAsync(png, ct);
        return png.ToArray();
    }

    private static string CreateFolder(string parent, string name)
    {
        string path = Path.Combine(parent, name);
        for (int i = 1; Directory.Exists(path) || File.Exists(path); i++)
            path = Path.Combine(parent, $"{name} ({i})");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
