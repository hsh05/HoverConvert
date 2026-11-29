using System.Diagnostics;
using System.IO;
using System.Windows;
using HoverConvert.Conversion;
using HoverConvert.UI;
using Forms = System.Windows.Forms;

namespace HoverConvert;

/// <summary>Notification-area icon with the app's menu.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _pause;
    private readonly Forms.ToolStripMenuItem _autostart;
    private readonly Action<bool> _setPaused;

    public TrayIcon(Action<bool> setPaused, Action exit)
    {
        _setPaused = setPaused;

        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
        var header = new Forms.ToolStripMenuItem($"HoverConvert {AppInfo.Version}") { Enabled = false };
        var howTo = new Forms.ToolStripMenuItem("How to use", null, (_, _) => App.ShowHowTo());
        _pause = new Forms.ToolStripMenuItem("Pause", null, (_, _) => TogglePause()) { CheckOnClick = false };
        _autostart = new Forms.ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleAutostart());
        var tools = new Forms.ToolStripMenuItem("Check optional tools", null, (_, _) => ShowToolStatus());
        var logs = new Forms.ToolStripMenuItem("Open log folder", null, (_, _) => OpenFolder(Log.Directory));
        var licenses = new Forms.ToolStripMenuItem("Licenses", null, (_, _) => Licenses.Show());
        var quit = new Forms.ToolStripMenuItem("Exit", null, (_, _) => exit());

        menu.Items.AddRange(new Forms.ToolStripItem[]
        {
            header, new Forms.ToolStripSeparator(), howTo, _pause, _autostart, tools, logs, licenses,
            new Forms.ToolStripSeparator(), quit
        });
        menu.Opening += (_, _) => { try { _autostart.Checked = Settings.StartWithWindows; } catch { } };

        _icon = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "HoverConvert – hold Ctrl and move over a file",
            ContextMenuStrip = menu,
            Visible = true
        };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) App.ShowHowTo(); };
    }

    private static System.Drawing.Icon LoadIcon()
    {
        var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/HoverConvert.ico"));
        using var s = res!.Stream;
        return new System.Drawing.Icon(s, Forms.SystemInformation.SmallIconSize);
    }

    private void TogglePause()
    {
        _pause.Checked = !_pause.Checked;
        _setPaused(_pause.Checked);
        _icon.Text = _pause.Checked ? "HoverConvert (paused)" : "HoverConvert – hold Ctrl and move over a file";
        Toasts.Show(ToastKind.Info, _pause.Checked ? "HoverConvert paused" : "HoverConvert resumed",
            _pause.Checked ? "Ctrl + move won't open the menu until you resume." : null, TimeSpan.FromSeconds(3));
    }

    private void ToggleAutostart()
    {
        try
        {
            Settings.StartWithWindows = !Settings.StartWithWindows;
            _autostart.Checked = Settings.StartWithWindows;
        }
        catch (Exception ex)
        {
            Log.Error("Changing autostart failed", ex);
            Toasts.Show(ToastKind.Error, "Couldn't change the startup setting", ex.Message);
        }
    }

    public static void ShowToolStatus()
    {
        Tools.ClearCache();
        var lines = new List<string>();
        var missing = new List<Tool>();
        foreach (var t in new[] { Tool.LibreOffice, Tool.Pandoc, Tool.Ffmpeg })
        {
            bool ok = Tools.Find(t) != null;
            if (!ok) missing.Add(t);
            string use = t switch
            {
                Tool.LibreOffice => "Office ↔ PDF/DOCX",
                Tool.Pandoc => "Markdown, HTML, TXT",
                _ => "audio and video"
            };
            lines.Add($"{(ok ? "✓" : "✗")}  {Tools.DisplayName(t)} — {use}");
        }
        lines.Add("Images and PDF text extraction are built in.");

        var toast = Toasts.Show(missing.Count == 0 ? ToastKind.Success : ToastKind.Info,
            missing.Count == 0 ? "All optional tools found" : "Optional tools",
            string.Join("\n", lines), TimeSpan.FromSeconds(15));
        if (missing.Count > 0)
        {
            string cmd = string.Join(" && ", missing.Select(Tools.InstallCommand));
            toast.SetActions(("Copy install command", () => Clipboard.SetText(cmd)));
        }
    }

    private static void OpenFolder(string dir)
    {
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

public static class AppInfo
{
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
}
