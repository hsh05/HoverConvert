using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace HoverConvert.Conversion;

/// <summary>The file can't be made meaningfully smaller. Not a failure: the original is already compact.</summary>
public sealed class NotSmallerException() : Exception("This file is already about as small as it gets.");

/// <summary>Makes PDFs and images smaller in the same format and at the same image size, without external tools.</summary>
public static class Compressor
{
    private const int Quality = 75;
    private const int PdfMaxSide = 2000;   // about 170 DPI on a full A4 page

    /// <summary>Returns a short "4.2 MB → 1.1 MB" summary. Throws <see cref="NotSmallerException"/> if nothing is gained.</summary>
    public static string Compress(string src, string dest, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        byte[] original = File.ReadAllBytes(src);
        byte[] result = ConversionCatalog.NormalizeExt(src) switch
        {
            "pdf" => CompressPdf(original, ct),
            "tiff" => CompressTiff(original),
            var ext => CompressImage(src, original, ext)
        };
        ct.ThrowIfCancellationRequested();

        if (result.Length >= original.Length * 0.97) throw new NotSmallerException();
        File.WriteAllBytes(dest, result);
        return $"{Size(original.Length)} → {Size(result.Length)} ({100 - 100.0 * result.Length / original.Length:0}% smaller)";
    }

    private static string Size(long bytes) =>
        bytes >= 1 << 20 ? $"{bytes / 1048576.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    // ---------------- images ----------------

    private static byte[] CompressImage(string src, byte[] original, string ext)
    {
        using (var data = SKData.CreateCopy(original))
        using (var codec = SKCodec.Create(data))
        {
            bool apng = ext == "png" && original.AsSpan(0, Math.Min(original.Length, 4096)).IndexOf("acTL"u8) >= 0;
            if (apng || codec is { FrameCount: > 1 })
                throw new NotSupportedException("Animated images can't be compressed without losing the animation.");
        }

        using var bmp = ImageConverter.Decode(src);
        switch (ext)
        {
            case "jpg":
                ImageConverter.FlattenOnWhite(bmp);
                return Encode(bmp, SKEncodedImageFormat.Jpeg, Quality);
            case "webp":
                return Encode(bmp, SKEncodedImageFormat.Webp, Quality);
            case "bmp":
                ImageConverter.FlattenOnWhite(bmp);
                return SavePalette(bmp, new BmpBitmapEncoder(), 256);
            case "gif":
                return SavePalette(bmp, new GifBitmapEncoder(), 64);
            case "png":
                byte[] lossless = Encode(bmp, SKEncodedImageFormat.Png, 100);
                // A 256-color palette is the big win, but WIC palettes can't hold soft transparency: those stay lossless.
                if (HasTransparency(bmp)) return lossless;
                byte[] palette = SavePalette(bmp, new PngBitmapEncoder(), 256);
                return palette.Length < lossless.Length ? palette : lossless;
            default:
                throw new NotSupportedException($"{ext.ToUpperInvariant()} can't be compressed.");
        }
    }

    private static byte[] Encode(SKBitmap bmp, SKEncodedImageFormat format, int quality)
    {
        using var data = bmp.Encode(format, quality) ?? throw new InvalidOperationException($"Encoding {format} failed.");
        return data.ToArray();
    }

    private static bool HasTransparency(SKBitmap bmp) => ImageConverter.ReadPixels(bmp).Any(p => p >> 24 != 255);

    private static byte[] SavePalette(SKBitmap bmp, BitmapEncoder encoder, int colors)
    {
        // Windows' palette conversion ignores transparent entries, so reduce the opaque picture
        // and then point the transparent pixels at an extra entry.
        bool transparent = HasTransparency(bmp);
        uint[] px = transparent ? ImageConverter.ReadPixels(bmp) : [];
        using var flat = bmp.Copy();
        ImageConverter.FlattenOnWhite(flat);

        var opaque = BitmapSource.Create(flat.Width, flat.Height, 96, 96, PixelFormats.Bgr32, null,
                                         flat.GetPixels(), flat.RowBytes * flat.Height, flat.RowBytes);
        var palette = new BitmapPalette(opaque, transparent ? colors - 1 : colors);
        BitmapSource indexed = new FormatConvertedBitmap(opaque, PixelFormats.Indexed8, palette, 0);

        if (transparent)
        {
            var indices = new byte[bmp.Width * bmp.Height];
            indexed.CopyPixels(indices, bmp.Width, 0);
            byte clear = (byte)palette.Colors.Count;
            for (int i = 0; i < indices.Length; i++)
                if (px[i] >> 24 < 128) indices[i] = clear;
            indexed = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96, PixelFormats.Indexed8,
                                          new BitmapPalette(palette.Colors.Append(Colors.Transparent).ToList()), indices, bmp.Width);
        }

        encoder.Frames.Add(BitmapFrame.Create(indexed));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Lossless, keeping every page, its pixel format and its DPI.</summary>
    private static byte[] CompressTiff(byte[] original)
    {
        try
        {
            using var input = new MemoryStream(original);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var encoder = new TiffBitmapEncoder { Compression = TiffCompressOption.Zip };
            foreach (var frame in decoder.Frames) encoder.Frames.Add(frame);
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
        catch (Exception ex) when (ex is FileFormatException or NotSupportedException)
        {
            throw new InvalidDataException("This image couldn't be read. It may be damaged or use an unsupported codec.", ex);
        }
    }

    // ---------------- PDF ----------------

    /// <summary>Re-encodes the pictures inside the PDF. Text, fonts, vectors, links and forms are left alone.</summary>
    private static byte[] CompressPdf(byte[] original, CancellationToken ct)
    {
        // Saving would silently drop the protection.
        if (IsEncrypted(original)) throw new NotSupportedException("This PDF is password-protected.");

        byte[] result;
        try
        {
            using var input = new MemoryStream(original);
            using var pdf = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
            if (pdf.Internals.Catalog.Elements.GetDictionary("/AcroForm") is { } form && (form.Elements.GetInteger("/SigFlags") & 1) != 0)
                throw new NotSupportedException("This PDF is digitally signed. Compressing it would break the signature.");

            pdf.Options.CompressContentStreams = true;
            pdf.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

            var images = pdf.Internals.GetAllObjects().OfType<PdfDictionary>()
                .Where(d => d.Stream != null && d.Elements.GetName("/Subtype") == "/Image").ToList();
            var masks = images.Select(d => d.Elements.GetDictionary("/SMask")).Where(m => m != null).ToHashSet();
            foreach (var image in images)
            {
                ct.ThrowIfCancellationRequested();
                if (!masks.Contains(image)) ShrinkImage(image);
            }

            using var output = new MemoryStream();
            pdf.Save(output, false);
            result = output.ToArray();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or NotSupportedException))
        {
            throw new InvalidDataException("This PDF couldn't be compressed. It may be damaged or use unsupported features.", ex);
        }

        if (result.Length < original.Length) VerifySameText(original, result);
        return result;
    }

    /// <summary>The trailer of every encrypted PDF refers to /Encrypt.</summary>
    private static bool IsEncrypted(byte[] pdf)
    {
        try
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(pdf);
            return doc.IsEncrypted;
        }
        catch { return pdf.AsSpan().IndexOf("/Encrypt"u8) >= 0; }
    }

    private static void ShrinkImage(PdfDictionary d)
    {
        var e = d.Elements;
        int w = e.GetInteger("/Width"), h = e.GetInteger("/Height");
        if ((long)w * h < 10_000 || e.GetInteger("/BitsPerComponent") != 8) return;
        // Features whose meaning depends on exact pixel values or dimensions.
        if (e.GetBoolean("/ImageMask") || e.ContainsKey("/Mask") || e.ContainsKey("/Decode")) return;
        if (e.GetDictionary("/SMask") is { } mask && mask.Elements.ContainsKey("/Matte")) return;

        int channels = Channels(e.GetValue("/ColorSpace"));
        if (channels == 0) return;

        byte[] raw = d.Stream!.Value;
        using SKBitmap? decoded = FilterName(e) switch
        {
            "/DCTDecode" when !e.ContainsKey("/DecodeParms") => DecodeJpeg(raw, w, h, channels),
            "/FlateDecode" => FromRaw(Unfilter(d), w, h, channels),
            _ => null
        };
        if (decoded == null) return;

        double scale = Math.Min(1.0, (double)PdfMaxSide / Math.Max(w, h));
        int nw = Math.Max(1, (int)Math.Round(w * scale)), nh = Math.Max(1, (int)Math.Round(h * scale));
        using SKBitmap? resized = scale < 1
            ? decoded.Resize(decoded.Info.WithSize(nw, nh), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
            : null;
        if (scale < 1 && resized == null) return;

        byte[] jpeg = Encode(resized ?? decoded, SKEncodedImageFormat.Jpeg, Quality);
        if (jpeg.Length >= raw.Length * 0.9) return;

        d.Stream.Value = jpeg;
        e.SetName("/Filter", "/DCTDecode");
        e.Remove("/DecodeParms");
        e.SetInteger("/Width", nw);
        e.SetInteger("/Height", nh);
        e.SetInteger("/Length", jpeg.Length);
    }

    private static PdfItem? Resolve(PdfItem? item) => item is PdfReference r ? r.Value : item;

    private static string? FilterName(PdfDictionary.DictionaryElements e) => Resolve(e.GetValue("/Filter")) switch
    {
        PdfName n => n.Value,
        PdfArray { Elements.Count: 1 } a => a.Elements.GetName(0),
        _ => null
    };

    /// <summary>3 for RGB, 1 for gray, 0 for anything that shouldn't be touched (CMYK, palettes, spot colors, ...).</summary>
    private static int Channels(PdfItem? item)
    {
        switch (Resolve(item))
        {
            case PdfName n: return n.Value switch { "/DeviceRGB" => 3, "/DeviceGray" => 1, _ => 0 };
            case PdfArray { Elements.Count: >= 2 } a:
                return a.Elements.GetName(0) switch
                {
                    "/CalRGB" => 3,
                    "/CalGray" => 1,
                    "/ICCBased" when a.Elements.GetDictionary(1) is { } icc && icc.Elements.GetInteger("/N") is 1 or 3
                        => a.Elements.GetDictionary(1)!.Elements.GetInteger("/N"),
                    _ => 0
                };
            default: return 0;
        }
    }

    /// <summary>Raw samples without color conversion: the PDF's own color space still applies to them.</summary>
    private static SKBitmap? DecodeJpeg(byte[] jpeg, int w, int h, int channels)
    {
        using var data = SKData.CreateCopy(jpeg);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.Info.Width != w || codec.Info.Height != h) return null;
        if (JpegComponents(jpeg) != channels) return null;
        var bmp = NewBitmap(w, h, channels);
        if (codec.GetPixels(bmp.Info, bmp.GetPixels()) == SKCodecResult.Success) return bmp;
        bmp.Dispose();
        return null;
    }

    /// <summary>Component count from the JPEG's start-of-frame marker, or 0 if there is none.</summary>
    private static int JpegComponents(byte[] j)
    {
        int i = 2;
        while (i + 9 < j.Length && j[i] == 0xFF)
        {
            byte m = j[i + 1];
            if (m == 0xFF) { i++; continue; }
            if (m is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)) return j[i + 9];
            i += 2 + (j[i + 2] << 8 | j[i + 3]);
        }
        return 0;
    }

    private static byte[]? Unfilter(PdfDictionary d)
    {
        // TIFF prediction keeps the data length, so a decoder that ignored it would go unnoticed below.
        if (d.Elements.ContainsKey("/DecodeParms")) return null;
        return d.Stream!.UnfilteredValue;
    }

    private static SKBitmap? FromRaw(byte[]? raw, int w, int h, int channels)
    {
        long expected = (long)w * h * channels;
        if (raw == null || raw.Length < expected || raw.Length > expected + 2) return null;  // some writers add a line break
        var bmp = NewBitmap(w, h, channels);
        var row = new byte[w * (channels == 1 ? 1 : 4)];
        for (int y = 0, p = 0; y < h; y++)
        {
            if (channels == 1) { Buffer.BlockCopy(raw, p, row, 0, w); p += w; }
            else
                for (int x = 0; x < w; x++, p += 3)
                {
                    row[x * 4] = raw[p + 2]; row[x * 4 + 1] = raw[p + 1]; row[x * 4 + 2] = raw[p]; row[x * 4 + 3] = 255;
                }
            System.Runtime.InteropServices.Marshal.Copy(row, 0, bmp.GetPixels() + y * bmp.RowBytes, row.Length);
        }
        return bmp;
    }

    private static SKBitmap NewBitmap(int w, int h, int channels) =>
        new(new SKImageInfo(w, h, channels == 1 ? SKColorType.Gray8 : SKColorType.Bgra8888, SKAlphaType.Opaque));

    /// <summary>Safety net: never hand out a PDF that lost pages or text.</summary>
    private static void VerifySameText(byte[] before, byte[] after)
    {
        using var a = UglyToad.PdfPig.PdfDocument.Open(before);
        using var b = UglyToad.PdfPig.PdfDocument.Open(after);
        bool same = a.NumberOfPages == b.NumberOfPages;
        for (int i = 1; same && i <= a.NumberOfPages; i++) same = a.GetPage(i).Text == b.GetPage(i).Text;
        if (!same) throw new InvalidDataException("Compressing would have damaged this PDF, so it was left as it is.");
    }
}
