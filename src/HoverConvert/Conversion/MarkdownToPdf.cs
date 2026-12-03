using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using Markdig;

namespace HoverConvert.Conversion;

/// <summary>
/// Markdown to PDF: Markdig turns the text into HTML, and Microsoft Edge, which comes with Windows, prints it.
/// Edge runs headless with a profile of its own, so it never touches the user's browser.
/// </summary>
public static class MarkdownToPdf
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()   // tables, task lists, footnotes, auto links, definition lists, ...
        .UseYamlFrontMatter()      // front matter is settings, not text
        .Build();

    public static async Task ConvertAsync(string src, string dest, CancellationToken ct)
    {
        string edge = Tools.Find(Tool.Edge) ?? throw new ToolMissingException(Tool.Edge);
        string markdown = await File.ReadAllTextAsync(src, ct);   // detects a BOM, UTF-8 otherwise

        string work = Path.Combine(Path.GetTempPath(), "HoverConvert", "md-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string page = Path.Combine(work, "page.html");
            await File.WriteAllTextAsync(page, ToHtml(markdown, src), new UTF8Encoding(false), ct);
            // Edge writes the PDF itself, so it gets a path of its own and the result is moved into place.
            string pdf = Path.Combine(work, "out.pdf");
            string profile = Path.Combine(work, "profile");
            await ProcessRunner.RunAsync(edge,
            [
                "--headless", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions",
                "--disable-sync", "--disable-background-networking", "--disable-component-update", "--no-pdf-header-footer",
                "--user-data-dir=" + profile,
                "--virtual-time-budget=15000",   // time for pictures to load
                "--print-to-pdf=" + pdf,
                new Uri(page).AbsoluteUri,
            ], TimeSpan.FromMinutes(2), ct);
            await WaitForEdgeAsync(profile, pdf, ct);

            if (!File.Exists(pdf) || new FileInfo(pdf).Length == 0)
                throw new InvalidOperationException("Microsoft Edge didn't produce a PDF.");
            File.Copy(pdf, dest, overwrite: true);
        }
        finally
        {
            // Edge can hold its profile for a moment after it exits.
            for (int i = 0; i < 5; i++)
            {
                try { Directory.Delete(work, true); break; }
                catch (IOException) { await Task.Delay(300, CancellationToken.None); }
                catch (UnauthorizedAccessException) { await Task.Delay(300, CancellationToken.None); }
            }
        }
    }

    /// <summary>
    /// msedge.exe may only be a launcher that hands the work to another Edge process and returns at once.
    /// That process holds a lock file in its profile while it runs, so the PDF is finished once the lock is gone.
    /// </summary>
    private static async Task WaitForEdgeAsync(string profile, string pdf, CancellationToken ct)
    {
        string lockFile = Path.Combine(profile, "lockfile");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            bool running = File.Exists(lockFile);
            // Printed and closed: done. Nothing after a while: Edge failed, and the caller says so.
            if (!running && (File.Exists(pdf) || clock.Elapsed > TimeSpan.FromSeconds(20))) return;
            if (clock.Elapsed > TimeSpan.FromMinutes(2))
                throw new TimeoutException("Microsoft Edge took too long to print the PDF.");
            await Task.Delay(150, ct);
        }
    }

    /// <summary>A complete page. Pictures and links are relative to the Markdown file's folder.</summary>
    internal static string ToHtml(string markdown, string src)
    {
        string body = Markdown.ToHtml(markdown, Pipeline);
        string folder = new Uri(Path.GetFullPath(Path.GetDirectoryName(src) ?? ".") + Path.DirectorySeparatorChar).AbsoluteUri;
        string title = WebUtility.HtmlEncode(Path.GetFileNameWithoutExtension(src));
        string paper = RegionInfo.CurrentRegion.IsMetric ? "A4" : "Letter";
        return $$"""
            <!DOCTYPE html>
            <html>
            <head>
            <meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src file: data: https: http:; style-src 'unsafe-inline'; font-src file: data:">
            <base href="{{folder}}">
            <title>{{title}}</title>
            <style>
            @page { size: {{paper}}; margin: 18mm 16mm; }
            html { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
            body { font: 11pt/1.55 "Segoe UI", "Segoe UI Emoji", "Segoe UI Symbol", Arial, sans-serif; color: #1f2328; margin: 0; overflow-wrap: break-word; }
            p, li, h1, h2, h3, h4, h5, h6, blockquote, td, th, dt, dd { unicode-bidi: plaintext; }
            h1, h2, h3, h4, h5, h6 { line-height: 1.25; margin: 1.3em 0 .5em; font-weight: 600; break-after: avoid; }
            h1 { font-size: 2em; padding-bottom: .25em; border-bottom: 1px solid #d1d9e0; }
            h2 { font-size: 1.5em; padding-bottom: .25em; border-bottom: 1px solid #d1d9e0; }
            h3 { font-size: 1.25em; } h4 { font-size: 1em; } h5 { font-size: .9em; } h6 { font-size: .85em; color: #59636e; }
            body > :first-child { margin-top: 0; }
            p, ul, ol, dl, table, pre, blockquote { margin: 0 0 .9em; }
            ul, ol { padding-inline-start: 2em; }
            li + li { margin-top: .2em; }
            li > ul, li > ol { margin: .2em 0 0; }
            ul.contains-task-list { list-style: none; padding-inline-start: 1.2em; }
            .task-list-item input { margin: 0 .4em 0 -1.2em; vertical-align: middle; }
            a { color: #0969da; text-decoration: none; }
            code, kbd, pre { font-family: Consolas, "Cascadia Mono", "Courier New", monospace; font-size: .88em; }
            code { background: #eff1f3; padding: .15em .35em; border-radius: 4px; }
            pre { background: #f6f8fa; padding: .9em 1em; border-radius: 6px; white-space: pre-wrap; line-height: 1.45; break-inside: avoid; }
            pre code { background: none; padding: 0; font-size: 1em; }
            kbd { border: 1px solid #d1d9e0; border-bottom-width: 2px; border-radius: 4px; padding: 0 .3em; }
            blockquote { margin-inline: 0; padding: 0 1em; color: #59636e; border-inline-start: .25em solid #d1d9e0; }
            table { border-collapse: collapse; display: table; max-width: 100%; }
            th, td { border: 1px solid #d1d9e0; padding: .35em .75em; vertical-align: top; }
            th { background: #f6f8fa; font-weight: 600; }
            tr { break-inside: avoid; }
            img { max-width: 100%; height: auto; }
            hr { border: 0; border-top: 1px solid #d1d9e0; margin: 1.5em 0; }
            dt { font-weight: 600; } dd { margin-inline-start: 1.5em; }
            .footnotes { font-size: .85em; color: #59636e; }
            </style>
            </head>
            <body>
            {{body}}
            </body>
            </html>
            """;
    }
}
