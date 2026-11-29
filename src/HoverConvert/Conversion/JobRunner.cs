using System.Diagnostics;
using System.IO;
using System.Windows;
using HoverConvert.UI;

namespace HoverConvert.Conversion;

/// <summary>Runs a conversion for one or more files and reports progress in a toast.</summary>
public static class JobRunner
{
    public static async void Start(IReadOnlyList<string> files, ConversionOption option)
    {
        string target = option.TargetExt.ToUpperInvariant();

        if (!option.IsAvailable && !Tools.IsAvailable(option.RequiredTool))
        {
            ShowToolMissing(option.RequiredTool, target);
            return;
        }

        // In a mixed selection, only convert the files this target makes sense for.
        var eligible = files.Where(f => ConversionCatalog.GetOptions(f).Any(o => o.TargetExt == option.TargetExt)).ToList();
        int skipped = files.Count - eligible.Count;
        if (eligible.Count == 0) return;

        using var cts = new CancellationTokenSource();
        string what = eligible.Count == 1 ? Path.GetFileName(eligible[0]) : $"{eligible.Count} files";
        var toast = Toasts.Show(ToastKind.Progress, $"Converting to {target}…", what);
        toast.SetProgress(eligible.Count == 1 ? null : 0);
        toast.SetActions(("Cancel", () => cts.Cancel()));

        var outputs = new List<string>();
        var notes = new List<string>();
        var errors = new List<(string file, Exception ex)>();
        var sw = Stopwatch.StartNew();
        int done = 0;

        try
        {
            // Up to 3 files in parallel; LibreOffice and FFmpeg have their own limits inside Converter.
            await Parallel.ForEachAsync(eligible, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = cts.Token },
                async (file, ct) =>
                {
                    try
                    {
                        var r = await Task.Run(() => Converter.ConvertAsync(file, option, ct), ct);
                        lock (outputs)
                        {
                            outputs.Add(r.OutputPath);
                            if (r.Note != null) notes.Add(r.Note);
                        }
                        Log.Info($"Converted '{file}' -> '{r.OutputPath}'");
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        lock (errors) errors.Add((file, ex));
                        Log.Error($"Converting '{file}' to {option.TargetExt} failed", ex);
                    }
                    int n = Interlocked.Increment(ref done);
                    if (eligible.Count > 1)
                        _ = Application.Current.Dispatcher.BeginInvoke(() =>
                        {
                            toast.SetProgress((double)n / eligible.Count);
                            toast.Set(ToastKind.Progress, $"Converting to {target}…", $"{n} of {eligible.Count} files");
                        });
                });
        }
        catch (OperationCanceledException)
        {
            Reuse(toast, ToastKind.Info, "Conversion cancelled",
                    outputs.Count > 0 ? $"{outputs.Count} file(s) were already converted." : null)
                 .SetActions().AutoClose(TimeSpan.FromSeconds(4));
            return;
        }

        Log.Info($"Job to {target}: {outputs.Count} ok, {errors.Count} failed, {skipped} skipped in {sw.ElapsedMilliseconds} ms");

        if (errors.Count == 0)
        {
            string title = outputs.Count == 1 ? $"Saved {Path.GetFileName(outputs[0])}" : $"Converted {outputs.Count} files to {target}";
            string? msg = notes.FirstOrDefault();
            if (skipped > 0) msg = (msg == null ? "" : msg + " ") + $"{skipped} file(s) skipped (can't become {target}).";
            toast = Reuse(toast, ToastKind.Success, title, msg);

            var actions = new List<(string, Action)>();
            if (outputs.Count == 1) actions.Add(("Open", () => OpenFile(outputs[0])));
            actions.Add(("Show in folder", () => ShowInFolder(outputs)));
            toast.SetActions(actions.ToArray()).AutoClose(TimeSpan.FromSeconds(notes.Count > 0 ? 10 : 6));
            return;
        }

        // Failures
        var (badFile, firstError) = errors[0];
        if (firstError is ToolMissingException tm)
        {
            toast.CloseAnimated();
            ShowToolMissing(tm.Tool, target);
            return;
        }

        string errTitle = eligible.Count == 1
            ? $"Couldn't convert {Path.GetFileName(badFile)}"
            : $"{errors.Count} of {eligible.Count} files failed";
        toast = Reuse(toast, ToastKind.Error, errTitle, Friendly(firstError));
        var errActions = new List<(string, Action)> { ("Copy details", () => CopyDetails(errors)) };
        if (outputs.Count > 0) errActions.Insert(0, ("Show converted", () => ShowInFolder(outputs)));
        toast.SetActions(errActions.ToArray()).AutoClose(TimeSpan.FromSeconds(15));
    }

    /// <summary>Updates the progress toast, or opens a new one if the user already closed it (the job keeps running).</summary>
    private static ToastWindow Reuse(ToastWindow toast, ToastKind kind, string title, string? message) =>
        toast.IsClosing ? Toasts.Show(kind, title, message) : toast.Set(kind, title, message);

    public static void ShowToolMissing(Tool tool, string target)
    {
        string name = Tools.DisplayName(tool);
        string cmd = Tools.InstallCommand(tool);
        Toasts.Show(ToastKind.Info, $"{target} needs {name}",
                $"Install it once and HoverConvert will find it automatically:\n{cmd}",
                TimeSpan.FromSeconds(20))
            .SetActions(("Copy install command", () => Clipboard.SetText(cmd)),
                        ("Install now", () => RunInTerminal(cmd)));
    }

    private static string Friendly(Exception ex) => ex switch
    {
        FileNotFoundException => "The file was moved or deleted.",
        UnauthorizedAccessException => "Windows denied access to the file or its folder.",
        IOException io when io.HResult == unchecked((int)0x80070020) => "The file is open in another program.",
        _ => ex.Message.Length > 220 ? ex.Message[..220] + "…" : ex.Message
    };

    private static void CopyDetails(List<(string file, Exception ex)> errors)
    {
        string text = string.Join(Environment.NewLine + Environment.NewLine, errors.Select(e => $"{e.file}{Environment.NewLine}{e.ex.Message}"));
        try { Clipboard.SetText(text); } catch { }
    }

    private static void OpenFile(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    private static void ShowInFolder(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", paths[0] } });
    }

    private static void RunInTerminal(string cmd) =>
        Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/k", cmd }, UseShellExecute = true });
}
