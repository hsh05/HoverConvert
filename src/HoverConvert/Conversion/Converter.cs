using System.IO;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace HoverConvert.Conversion;

/// <summary>Result of one file conversion. <see cref="Note"/> carries a warning worth showing (e.g. a fallback was used).</summary>
public sealed record ConversionOutcome(string OutputPath, string? Note = null);

/// <summary>Performs a single conversion. Output goes next to the source as "name.ext", or "name (1).ext" if taken.</summary>
public static class Converter
{
    // One LibreOffice at a time: parallel runs on one profile fail. FFmpeg is heavy, so two at a time.
    private static readonly SemaphoreSlim LibreOfficeGate = new(1, 1);
    private static readonly SemaphoreSlim FfmpegGate = new(2, 2);
    private static readonly object NameGate = new();

    public static async Task<ConversionOutcome> ConvertAsync(string source, ConversionOption option, CancellationToken ct)
    {
        if (!File.Exists(source)) throw new FileNotFoundException("The file no longer exists.", source);

        if (option.Category == Category.Image && !option.IsCompress && ConversionCatalog.NormalizeExt(source) == "pdf")
            return await PdfRenderer.ToImagesAsync(source, option.TargetExt, () => ReserveOutputPath(source, option.TargetExt), ct);

        // Compressing keeps the extension exactly as it was (.jpeg stays .jpeg).
        string target = option.IsCompress
            ? ReserveOutputPath(source, Path.GetExtension(source).TrimStart('.'), " (compressed)")
            : ReserveOutputPath(source, option.TargetExt);
        try
        {
            string? note = await Dispatch(source, target, option, ct);
            var fi = new FileInfo(target);
            if (!fi.Exists || fi.Length == 0) throw new InvalidOperationException("The converter finished but produced no output.");
            return new ConversionOutcome(target, note);
        }
        catch
        {
            TryDelete(target);
            throw;
        }
    }

    private static async Task<string?> Dispatch(string src, string dest, ConversionOption opt, CancellationToken ct)
    {
        string srcExt = ConversionCatalog.NormalizeExt(src);
        string t = opt.TargetExt;

        if (opt.IsCompress)
            return await Task.Run(() => Compressor.Compress(src, dest, ct), ct);

        if (opt.RequiredTool == Tool.Ffmpeg)
        {
            await Ffmpeg(src, dest, t, ConversionCatalog.VideoExts.Contains(Path.GetExtension(src).TrimStart('.').ToLowerInvariant()), ct);
            return null;
        }

        if (opt.Category == Category.Image)
        {
            await ImageConverter.ConvertAsync(src, dest, t, ct);
            return null;
        }

        switch (t)
        {
            case "pdf" when opt.RequiredTool == Tool.Edge:
                await MarkdownToPdf.ConvertAsync(src, dest, ct);
                return null;

            case "pdf" when opt.RequiredTool == Tool.None:
                await Task.Run(() => ImageConverter.ToPdf(src, dest, ct), ct);
                return null;

            case "pdf":
                await LibreOffice(src, dest, "pdf", ct);
                return null;

            case "docx" when srcExt == "pdf":
                return await Task.Run(() => PdfToWord.ConvertAsync(src, dest, ct), ct);

            case "docx" when opt.RequiredTool == Tool.LibreOffice:
                await LibreOffice(src, dest, "docx", ct);
                return null;

            case "md" or "txt" when srcExt == "pdf":
                await Task.Run(() => PdfToText(src, dest, markdown: t == "md"), ct);
                return null;

            default:
                await Pandoc(src, dest, t, ct);
                return null;
        }
    }

    // ---------------- output naming ----------------

    /// <summary>Picks "name.ext" or the first free "name (n).ext" and creates an empty placeholder so parallel jobs never collide.</summary>
    private static string ReserveOutputPath(string source, string ext, string suffix = "")
    {
        string dir = Path.GetDirectoryName(source) ?? ".";
        string baseName = Path.GetFileNameWithoutExtension(source) + suffix;
        lock (NameGate)
        {
            string path = Path.Combine(dir, $"{baseName}.{ext}");
            for (int i = 1; File.Exists(path) || Directory.Exists(path); i++)
                path = Path.Combine(dir, $"{baseName} ({i}).{ext}");
            File.WriteAllBytes(path, Array.Empty<byte>());
            return path;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    // ---------------- FFmpeg ----------------

    private static async Task Ffmpeg(string src, string dest, string target, bool sourceIsVideo, CancellationToken ct)
    {
        string exe = Tools.Find(Tool.Ffmpeg) ?? throw new ToolMissingException(Tool.Ffmpeg);
        var common = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-i", src };

        List<string> Encode() => target switch
        {
            "mp3" => new() { "-vn", "-c:a", "libmp3lame", "-q:a", "2" },
            "m4a" => new() { "-vn", "-c:a", "aac", "-b:a", "192k" },
            "ogg" => new() { "-vn", "-c:a", "libvorbis", "-q:a", "5" },
            "flac" => new() { "-vn", "-c:a", "flac" },
            "wav" => new() { "-vn", "-c:a", "pcm_s16le" },
            "mp4" => new() { "-c:v", "libx264", "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart" },
            "mkv" => new() { "-c:v", "libx264", "-preset", "medium", "-crf", "20", "-c:a", "aac", "-b:a", "192k" },
            "webm" => new() { "-c:v", "libvpx-vp9", "-crf", "32", "-b:v", "0", "-row-mt", "1", "-c:a", "libopus", "-b:a", "128k" },
            // 480px wide, 12 fps, palette generated from the clip for decent colors.
            "gif" => new() { "-vf", "fps=12,scale=480:-1:flags=lanczos,split[a][b];[a]palettegen[p];[b][p]paletteuse", "-loop", "0" },
            _ => new()
        };

        await FfmpegGate.WaitAsync(ct);
        try
        {
            // Changing only the container (e.g. MKV -> MP4 with H.264 inside) is near-instant and lossless: try that first.
            if (sourceIsVideo && target is "mp4" or "mkv")
            {
                try
                {
                    var copy = new List<string>(common) { "-c", "copy" };
                    if (target == "mp4") copy.AddRange(new[] { "-movflags", "+faststart" });
                    if (target == "mkv") copy.InsertRange(copy.Count - 2, new[] { "-map", "0" });
                    copy.Add(dest);
                    await ProcessRunner.RunAsync(exe, copy, null, ct);
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Info($"Stream copy to {target} not possible, re-encoding: {ex.Message}");
                }
            }

            var args = new List<string>(common);
            args.AddRange(Encode());
            args.Add(dest);
            await ProcessRunner.RunAsync(exe, args, null, ct);
        }
        finally { FfmpegGate.Release(); }
    }

    // ---------------- Pandoc ----------------

    private static async Task Pandoc(string src, string dest, string target, CancellationToken ct)
    {
        string exe = Tools.Find(Tool.Pandoc) ?? throw new ToolMissingException(Tool.Pandoc);
        string dir = Path.GetDirectoryName(dest)!;
        var args = new List<string> { src, "-o", dest };
        switch (target)
        {
            case "md":
                args.AddRange(new[] { "-t", "gfm", "--wrap=none" });
                // Keep pictures: Pandoc writes them to a "<name>_media" folder next to the .md (only if there are any).
                args.Add("--extract-media=" + Path.GetFileNameWithoutExtension(dest) + "_media");
                break;
            case "txt":
                args.AddRange(new[] { "-t", "plain", "--wrap=none" });
                break;
            case "html":
                args.AddRange(new[] { "-s", "--embed-resources", "--metadata", "title=" + Path.GetFileNameWithoutExtension(src) });
                break;
        }
        await ProcessRunner.RunAsync(exe, args, TimeSpan.FromMinutes(3), ct, workingDirectory: dir);
    }

    // ---------------- LibreOffice ----------------

    private static async Task LibreOffice(string src, string dest, string target, CancellationToken ct)
    {
        string exe = Tools.Find(Tool.LibreOffice) ?? throw new ToolMissingException(Tool.LibreOffice);

        // Own profile, so an open LibreOffice window never blocks or interferes with us.
        string profile = Path.Combine(Log.Directory, "lo-profile");
        Directory.CreateDirectory(profile);

        // Convert a copy with a plain ASCII name in a temp folder (avoids Unicode-path and file-lock problems).
        string tmp = Path.Combine(Path.GetTempPath(), "HoverConvert_" + Guid.NewGuid().ToString("N"));
        string outDir = Path.Combine(tmp, "out");
        Directory.CreateDirectory(outDir);

        await LibreOfficeGate.WaitAsync(ct);
        try
        {
            string input = Path.Combine(tmp, "input" + Path.GetExtension(src).ToLowerInvariant());
            File.Copy(src, input);

            var args = new List<string>
            {
                "--headless", "--norestore", "--nolockcheck", "--nodefault", "--nologo",
                "-env:UserInstallation=" + new Uri(profile).AbsoluteUri
            };
            args.AddRange(new[] { "--convert-to", target == "docx" ? "docx:MS Word 2007 XML" : target, input, "--outdir", outDir });

            await ProcessRunner.RunAsync(exe, args, TimeSpan.FromMinutes(5), ct);

            string produced = Path.Combine(outDir, "input." + target);
            if (!File.Exists(produced))
                throw new InvalidOperationException("LibreOffice could not convert this file.");
            File.Move(produced, dest, overwrite: true);
        }
        finally
        {
            LibreOfficeGate.Release();
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    // ---------------- PDF (built in, PdfPig) ----------------

    private static IEnumerable<string> PdfPages(string src)
    {
        using var doc = PdfDocument.Open(src);
        foreach (var page in doc.GetPages())
            yield return ContentOrderTextExtractor.GetText(page);
    }

    private static void PdfToText(string src, string dest, bool markdown)
    {
        var sb = new StringBuilder();
        bool any = false;
        int n = 0;
        foreach (string text in PdfPages(src))
        {
            if (markdown && n++ > 0) sb.AppendLine().AppendLine("---").AppendLine();
            if (!string.IsNullOrWhiteSpace(text)) any = true;
            sb.AppendLine(text);
        }
        if (!any) throw new InvalidOperationException("This PDF has no text layer (it is probably scanned), so there is nothing to extract.");
        File.WriteAllText(dest, sb.ToString(), new UTF8Encoding(false));
    }
}

/// <summary>Thrown when a conversion needs a program that is not installed.</summary>
public sealed class ToolMissingException(Tool tool)
    : Exception($"{Tools.DisplayName(tool)} is not installed.")
{
    public Tool Tool { get; } = tool;
}
