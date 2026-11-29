using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace HoverConvert.Conversion;

/// <summary>
/// Image conversions without external tools.
/// Decoding: SkiaSharp (PNG, JPG, WebP, GIF, BMP, ICO), falling back to Windows' WIC codecs (TIFF and anything else Windows can read).
/// Encoding: SkiaSharp for PNG/JPG/WebP, WIC for GIF/TIFF, small built-in writers for BMP and ICO.
/// Only the first frame of animated images is converted.
/// </summary>
public static class ImageConverter
{
    private static readonly int[] IconSizes = { 16, 24, 32, 48, 64, 128, 256 };

    public static Task ConvertAsync(string src, string dest, string target, CancellationToken ct) =>
        Task.Run(() => Convert(src, dest, target), ct);

    private static void Convert(string src, string dest, string target)
    {
        using var image = Decode(src);
        Encode(image, dest, target);
    }

    /// <summary>Re-encodes an image that is already in memory (a rendered PDF page).</summary>
    public static void Convert(byte[] encoded, string dest, string target)
    {
        var size = SKBitmap.DecodeBounds(encoded);
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var image = SKBitmap.Decode(encoded, info) ?? throw new InvalidDataException("The rendered page couldn't be read.");
        Encode(image, dest, target);
    }

    private static void Encode(SKBitmap image, string dest, string target)
    {
        switch (target)
        {
            case "png": Save(image, dest, SKEncodedImageFormat.Png, 100); break;
            case "webp": Save(image, dest, SKEncodedImageFormat.Webp, 90); break;
            case "jpg":
                FlattenOnWhite(image);
                Save(image, dest, SKEncodedImageFormat.Jpeg, 92);
                break;
            case "bmp":
                FlattenOnWhite(image);
                WriteBmp24(image, dest);
                break;
            case "gif": SaveWic(image, dest, new GifBitmapEncoder()); break;
            case "tiff": SaveWic(image, dest, new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw }); break;
            case "ico": WriteIco(image, dest); break;
            default: throw new NotSupportedException($"Unsupported image format: {target}");
        }
    }

    // ---------------- PDF ----------------

    /// <summary>One page per image (one per frame for multi-page TIFF scans): natural size at 96 DPI, but at most A4 length.</summary>
    public static void ToPdf(string src, string dest, CancellationToken ct)
    {
        string ext = ConversionCatalog.NormalizeExt(src);
        // JPGs stay JPEG-compressed inside the PDF; everything else is stored losslessly (over 100 = lossless).
        var metadata = new SKDocumentPdfMetadata { RasterDpi = 300, EncodingQuality = ext == "jpg" ? 92 : 101, Creation = DateTime.Now };

        using var fs = File.Create(dest);
        using var pdf = SKDocument.CreatePdf(fs, metadata) ?? throw new InvalidOperationException("Creating the PDF failed.");
        int pages = ext == "tiff" ? ReadWic(src, d => d.Frames.Count) : 1;
        for (int i = 0; i < pages; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var image = ext == "tiff" ? DecodeWithWic(src, i) : Decode(src);
            AddPage(pdf, image);
        }
        pdf.Close();
    }

    private static void AddPage(SKDocument pdf, SKBitmap bmp)
    {
        const float a4Long = 842f;
        float scale = Math.Min(72f / 96f, a4Long / Math.Max(bmp.Width, bmp.Height));
        float w = Math.Max(1, bmp.Width * scale), h = Math.Max(1, bmp.Height * scale);
        bmp.SetImmutable();
        using var image = SKImage.FromBitmap(bmp);
        using var canvas = pdf.BeginPage(w, h);
        canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
        pdf.EndPage();
    }

    // ---------------- decoding ----------------

    private static T ReadWic<T>(string src, Func<BitmapDecoder, T> read)
    {
        try
        {
            using var fs = File.OpenRead(src);
            return read(BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                                             BitmapCacheOption.OnLoad));
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or COMException)
        {
            throw new InvalidDataException("This image couldn't be read. It may be damaged or use an unsupported codec.", ex);
        }
    }

    /// <summary>Decodes to straight-alpha BGRA, applying the EXIF rotation.</summary>
    internal static SKBitmap Decode(string src)
    {
        using (var codec = SKCodec.Create(src))
        {
            if (codec != null)
            {
                var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul,
                                           SKColorSpace.CreateSrgb()); // converts wide-gamut photos instead of washing them out
                var bmp = new SKBitmap(info);
                var result = codec.GetPixels(info, bmp.GetPixels());
                if (result is SKCodecResult.Success or SKCodecResult.IncompleteInput)
                    return ApplyOrientation(bmp, codec.EncodedOrigin);
                bmp.Dispose();
            }
        }
        return DecodeWithWic(src);
    }

    private static SKBitmap DecodeWithWic(string src, int index = 0)
    {
        BitmapSource frame = ReadWic(src, d => new FormatConvertedBitmap(d.Frames[index], PixelFormats.Bgra32, null, 0));

        int w = frame.PixelWidth, h = frame.PixelHeight;
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        frame.CopyPixels(new System.Windows.Int32Rect(0, 0, w, h), bmp.GetPixels(), bmp.RowBytes * h, bmp.RowBytes);
        return bmp;
    }

    internal static uint[] ReadPixels(SKBitmap bmp)
    {
        var px = new uint[bmp.Width * bmp.Height];
        if (bmp.RowBytes == bmp.Width * 4)
        {
            Marshal.Copy(bmp.GetPixels(), (int[])(object)px, 0, px.Length);
        }
        else
        {
            var row = new int[bmp.Width];
            for (int y = 0; y < bmp.Height; y++)
            {
                Marshal.Copy(bmp.GetPixels() + y * bmp.RowBytes, row, 0, bmp.Width);
                Buffer.BlockCopy(row, 0, px, y * bmp.Width * 4, bmp.Width * 4);
            }
        }
        return px;
    }

    private static SKBitmap FromPixels(uint[] px, int w, int h)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        WritePixels(bmp, px);
        return bmp;
    }

    private static void WritePixels(SKBitmap bmp, uint[] px)
    {
        int w = bmp.Width, h = bmp.Height;
        var row = new int[w];
        for (int y = 0; y < h; y++)
        {
            Buffer.BlockCopy(px, y * w * 4, row, 0, w * 4);
            Marshal.Copy(row, 0, bmp.GetPixels() + y * bmp.RowBytes, w);
        }
    }

    /// <summary>Rotates/flips so the image looks the way the camera intended (EXIF orientation).</summary>
    private static SKBitmap ApplyOrientation(SKBitmap bmp, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft) return bmp;
        int w = bmp.Width, h = bmp.Height;
        uint[] s = ReadPixels(bmp);
        bool swap = origin >= SKEncodedOrigin.LeftTop;
        int dw = swap ? h : w, dh = swap ? w : h;
        var d = new uint[s.Length];

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            (int dx, int dy) = origin switch
            {
                SKEncodedOrigin.TopRight => (w - 1 - x, y),
                SKEncodedOrigin.BottomRight => (w - 1 - x, h - 1 - y),
                SKEncodedOrigin.BottomLeft => (x, h - 1 - y),
                SKEncodedOrigin.LeftTop => (y, x),
                SKEncodedOrigin.RightTop => (h - 1 - y, x),
                SKEncodedOrigin.RightBottom => (h - 1 - y, w - 1 - x),
                SKEncodedOrigin.LeftBottom => (y, w - 1 - x),
                _ => (x, y)
            };
            d[dy * dw + dx] = s[y * w + x];
        }
        bmp.Dispose();
        return FromPixels(d, dw, dh);
    }

    // ---------------- encoding ----------------

    private static void Save(SKBitmap bmp, string dest, SKEncodedImageFormat format, int quality)
    {
        using var data = bmp.Encode(format, quality)
                         ?? throw new InvalidOperationException($"Encoding {format} failed.");
        using var fs = File.Create(dest);
        data.SaveTo(fs);
    }

    /// <summary>JPG and BMP have no transparency: blend onto white instead of turning transparent areas black.</summary>
    internal static void FlattenOnWhite(SKBitmap bmp)
    {
        uint[] px = ReadPixels(bmp);
        bool changed = false;
        for (int i = 0; i < px.Length; i++)
        {
            uint p = px[i];
            uint a = p >> 24;
            if (a == 255) continue;
            changed = true;
            uint b = p & 0xFF, g = (p >> 8) & 0xFF, r = (p >> 16) & 0xFF;
            b = (b * a + 255 * (255 - a)) / 255;
            g = (g * a + 255 * (255 - a)) / 255;
            r = (r * a + 255 * (255 - a)) / 255;
            px[i] = 0xFF000000 | (r << 16) | (g << 8) | b;
        }
        if (changed) WritePixels(bmp, px);
    }

    private static void SaveWic(SKBitmap bmp, string dest, BitmapEncoder encoder)
    {
        var source = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96, PixelFormats.Bgra32, null,
                                         bmp.GetPixels(), bmp.RowBytes * bmp.Height, bmp.RowBytes);
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var fs = File.Create(dest);
        encoder.Save(fs);
    }

    private static void WriteBmp24(SKBitmap bmp, string dest)
    {
        int w = bmp.Width, h = bmp.Height;
        int stride = (w * 3 + 3) & ~3;
        uint[] px = ReadPixels(bmp);

        using var fs = File.Create(dest);
        using var bw = new BinaryWriter(fs);
        bw.Write((byte)'B'); bw.Write((byte)'M');
        bw.Write(54 + stride * h); bw.Write(0); bw.Write(54);         // file header
        bw.Write(40); bw.Write(w); bw.Write(h); bw.Write((short)1); bw.Write((short)24);
        bw.Write(0); bw.Write(stride * h); bw.Write(2835); bw.Write(2835); bw.Write(0); bw.Write(0); // info header (72 DPI)

        var row = new byte[stride];
        for (int y = h - 1; y >= 0; y--) // bottom-up
        {
            for (int x = 0; x < w; x++)
            {
                uint p = px[y * w + x];
                row[x * 3] = (byte)p; row[x * 3 + 1] = (byte)(p >> 8); row[x * 3 + 2] = (byte)(p >> 16);
            }
            bw.Write(row);
        }
    }

    /// <summary>Multi-size .ico with PNG-compressed entries (supported since Windows Vista). Non-square images are padded.</summary>
    private static void WriteIco(SKBitmap bmp, string dest)
    {
        int largest = Math.Max(bmp.Width, bmp.Height);
        var sizes = IconSizes.Where(s => s <= Math.Max(largest, 16)).ToList();
        var pngs = new List<byte[]>();

        foreach (int s in sizes)
        {
            double k = (double)s / largest;
            int fw = Math.Max(1, (int)Math.Round(bmp.Width * k)), fh = Math.Max(1, (int)Math.Round(bmp.Height * k));
            using var scaled = bmp.Resize(new SKImageInfo(fw, fh, SKColorType.Bgra8888, SKAlphaType.Unpremul),
                                          new SKSamplingOptions(SKCubicResampler.Mitchell))
                               ?? throw new InvalidOperationException("Resizing failed.");
            // Center on a transparent square canvas.
            uint[] src = ReadPixels(scaled);
            var dst = new uint[s * s];
            int ox = (s - fw) / 2, oy = (s - fh) / 2;
            for (int y = 0; y < fh; y++)
                Array.Copy(src, y * fw, dst, (y + oy) * s + ox, fw);
            using var square = FromPixels(dst, s, s);
            using var data = square.Encode(SKEncodedImageFormat.Png, 100);
            pngs.Add(data.ToArray());
        }

        using var fs = File.Create(dest);
        using var w = new BinaryWriter(fs);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Count);
        int offset = 6 + 16 * sizes.Count;
        for (int i = 0; i < sizes.Count; i++)
        {
            byte dim = sizes[i] >= 256 ? (byte)0 : (byte)sizes[i];
            w.Write(dim); w.Write(dim); w.Write((byte)0); w.Write((byte)0);
            w.Write((ushort)1); w.Write((ushort)32);
            w.Write((uint)pngs[i].Length); w.Write((uint)offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }
}
