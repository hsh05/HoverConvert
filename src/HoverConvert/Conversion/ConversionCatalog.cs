using System.IO;

namespace HoverConvert.Conversion;

public enum Category { Document, Image, Audio, Video }

/// <summary>One entry in the radial menu: a target format and what it needs.</summary>
public sealed record ConversionOption(string TargetExt, Tool RequiredTool, Category Category)
{
    /// <summary>Whether the required tool was found when the menu was built.</summary>
    public bool IsAvailable { get; init; } = true;

    /// <summary>Pseudo target: make the file smaller and keep its format.</summary>
    public const string Compress = "compress";
    public bool IsCompress => TargetExt == Compress;
}

/// <summary>Which conversions are offered for which file types.</summary>
public static class ConversionCatalog
{
    public static readonly string[] ImageExts = { "png", "jpg", "jpeg", "webp", "bmp", "gif", "tif", "tiff" };
    public static readonly string[] AudioExts = { "mp3", "wav", "flac", "m4a", "aac", "ogg", "opus", "wma" };
    public static readonly string[] VideoExts = { "mp4", "mkv", "avi", "mov", "webm", "wmv", "m4v", "flv" };

    private static readonly string[] OfficeToPdf = { "docx", "doc", "rtf", "odt", "txt", "pptx", "ppt", "odp", "xlsx", "xls", "ods" };
    private static readonly string[] OfficeToDocx = { "doc", "rtf", "odt", "txt" };
    private static readonly string[] PandocToMd = { "docx", "odt", "rtf", "html", "htm", "pptx", "xlsx", "epub" };
    private static readonly string[] PandocToTxt = { "docx", "odt", "rtf", "html", "htm", "md", "epub" };
    private static readonly string[] PandocToHtml = { "md", "docx", "odt", "epub" };

    public static string NormalizeExt(string pathOrExt)
    {
        string ext = (pathOrExt.Contains('.') ? Path.GetExtension(pathOrExt) : pathOrExt).TrimStart('.').ToLowerInvariant();
        return ext switch { "jpeg" => "jpg", "tif" => "tiff", "htm" => "html", _ => ext };
    }

    /// <summary>
    /// In a mixed selection, only the files this target makes sense for. Each keeps its own option,
    /// because the same target can need a different converter (PNG vs. DOCX to PDF).
    /// </summary>
    public static List<(string File, ConversionOption Option)> Match(IEnumerable<string> files, string target) =>
        files.Select(f => (File: f, Option: GetOptions(f).FirstOrDefault(o => o.TargetExt == target)))
             .Where(e => e.Option != null)
             .Select(e => (e.File, e.Option!))
             .ToList();

    public static List<ConversionOption> GetOptions(string filePath)
    {
        string raw = Path.GetExtension(filePath).TrimStart('.').ToLowerInvariant();
        string ext = NormalizeExt(raw);
        var list = new List<ConversionOption>();
        void Add(string target, Tool tool, Category cat) { if (target != ext) list.Add(new(target, tool, cat)); }

        // ----- documents -----
        if (OfficeToPdf.Contains(raw)) Add("pdf", Tool.LibreOffice, Category.Document);
        if (raw is "md" or "markdown") Add("pdf", Tool.Edge, Category.Document);

        if (raw == "pdf") Add("docx", Tool.None, Category.Document);
        else if (OfficeToDocx.Contains(raw)) Add("docx", Tool.LibreOffice, Category.Document);
        else if (raw == "md" || raw == "html" || raw == "htm" || raw == "epub") Add("docx", Tool.Pandoc, Category.Document);

        if (raw == "pdf") Add("md", Tool.None, Category.Document);
        else if (PandocToMd.Contains(raw)) Add("md", Tool.Pandoc, Category.Document);

        if (raw == "pdf") Add("txt", Tool.None, Category.Document);
        else if (PandocToTxt.Contains(raw)) Add("txt", Tool.Pandoc, Category.Document);

        if (PandocToHtml.Contains(raw)) Add("html", Tool.Pandoc, Category.Document);

        // ----- PDF <-> images (built in) -----
        if (raw == "pdf")
        {
            Add("jpg", Tool.None, Category.Image);
            Add(ConversionOption.Compress, Tool.None, Category.Document);
        }
        if (ImageExts.Contains(raw)) Add("pdf", Tool.None, Category.Document);

        // ----- images (built in) -----
        if (ImageExts.Contains(raw))
            foreach (var t in new[] { "png", "jpg", "webp", "gif", "bmp", "tiff", "ico" })
                Add(t, Tool.None, Category.Image);
        if (ImageExts.Contains(raw)) Add(ConversionOption.Compress, Tool.None, Category.Image);

        // ----- audio / video (FFmpeg) -----
        if (AudioExts.Contains(raw))
            foreach (var t in new[] { "mp3", "m4a", "flac", "wav", "ogg" })
                Add(t, Tool.Ffmpeg, Category.Audio);

        if (VideoExts.Contains(raw))
        {
            foreach (var t in new[] { "mp4", "mkv", "webm" }) Add(t, Tool.Ffmpeg, Category.Video);
            Add("mp3", Tool.Ffmpeg, Category.Audio);
            Add("gif", Tool.Ffmpeg, Category.Image);
        }

        // Tool lookups touch the disk: do them once per tool, not per option.
        var available = list.Select(o => o.RequiredTool).Distinct().ToDictionary(t => t, Tools.IsAvailable);
        return list.Select(o => o with { IsAvailable = available[o.RequiredTool] }).ToList();
    }
}
