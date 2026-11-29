using System.Diagnostics;
using System.IO;

namespace HoverConvert.Conversion;

public static class ProcessRunner
{
    /// <summary>
    /// Runs a program with no window. Throws with its error output on a non-zero exit code.
    /// Kills the whole process tree on cancellation or timeout.
    /// </summary>
    public static async Task RunAsync(string exe, IEnumerable<string> args, TimeSpan? timeout, CancellationToken ct,
                                      string? workingDirectory = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        if (workingDirectory != null) psi.WorkingDirectory = workingDirectory;
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {Path.GetFileName(exe)}.");
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = p.StandardError.ReadToEndAsync(CancellationToken.None);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout is { } t) cts.CancelAfter(t);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException($"{Path.GetFileNameWithoutExtension(exe)} did not finish within {timeout?.TotalMinutes:0} minutes and was stopped.");
        }

        if (p.ExitCode != 0)
        {
            string msg = ((await stderr) + "\n" + (await stdout)).Trim();
            if (msg.Length > 500) msg = "…" + msg[^500..];
            throw new InvalidOperationException($"{Path.GetFileNameWithoutExtension(exe)} failed (exit code {p.ExitCode}).\n{msg}".Trim());
        }
    }
}
