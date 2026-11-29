using System.IO;
using System.Windows;
using System.Windows.Automation;

namespace HoverConvert;

/// <summary>The file under the cursor, plus the rest of the Explorer selection when the hovered file is part of it.</summary>
public sealed class HoverTarget
{
    public required string Path { get; init; }
    /// <summary>Item bounds in physical screen pixels.</summary>
    public required Rect Bounds { get; init; }
    /// <summary>All selected files (including <see cref="Path"/>) when the hovered file is selected; otherwise just <see cref="Path"/>.</summary>
    public required IReadOnlyList<string> Files { get; init; }
}

/// <summary>
/// Finds the file under the mouse in File Explorer or on the desktop.
/// Must run on an STA thread (see <see cref="StaWorker"/>): it uses UI Automation and the Shell COM API.
/// </summary>
public static class ExplorerHelper
{
    public static HoverTarget? GetHoveredItem(int x, int y)
    {
        try
        {
            IntPtr hwnd = Native.WindowFromPoint(new Native.POINT { X = x, Y = y });
            if (hwnd == IntPtr.Zero) return null;

            // Top-level window that owns the control: CabinetWClass = Explorer, Progman/WorkerW = desktop.
            IntPtr root = Native.GetAncestor(hwnd, Native.GA_ROOT);
            if (root == IntPtr.Zero) root = hwnd;
            string cls = Native.GetClassName(root);
            bool isDesktop = cls is "Progman" or "WorkerW";
            if (cls != "CabinetWClass" && !isDesktop) return null;

            var el = AutomationElement.FromPoint(new Point(x, y));
            AutomationElement? item = el;
            for (int depth = 0; item != null && depth < 12; depth++)
            {
                var type = item.Current.ControlType;
                if (type == ControlType.ListItem || type == ControlType.DataItem) break;
                item = TreeWalker.ControlViewWalker.GetParent(item);
            }
            if (item == null) return null;

            string name = item.Current.Name;
            Rect bounds = item.Current.BoundingRectangle;
            if (string.IsNullOrWhiteSpace(name)) return null;

            if (isDesktop)
            {
                string? p = FindInFolder(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name)
                         ?? FindInFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), name);
                return p == null ? null : new HoverTarget { Path = p, Bounds = bounds, Files = new[] { p } };
            }

            string title = "";
            try { title = AutomationElement.FromHandle(root).Current.Name ?? ""; } catch { }

            // With tabs, several shell views share one window handle; try the one whose name matches the title first.
            var views = GetExplorerViews(root)
                .OrderByDescending(v => v.LocationName.Length > 0 && title.StartsWith(v.LocationName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var view in views)
            {
                string? path = FindInFolder(view.FolderPath, name, view.Selected);
                if (path == null) continue;

                bool inSelection = view.Selected.Contains(path, StringComparer.OrdinalIgnoreCase);
                IReadOnlyList<string> files = inSelection && view.Selected.Count > 1 ? view.Selected : new[] { path };
                return new HoverTarget { Path = path, Bounds = bounds, Files = files };
            }

            Log.Info($"Could not resolve '{name}' to a file (folder, virtual location or search results).");
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("Explorer lookup failed", ex);
            return null;
        }
    }

    private sealed record ShellView(string FolderPath, string LocationName, List<string> Selected);

    private static List<ShellView> GetExplorerViews(IntPtr rootHwnd)
    {
        var result = new List<ShellView>();
        Type? t = Type.GetTypeFromProgID("Shell.Application");
        if (t == null) return result;

        dynamic shell = Activator.CreateInstance(t)!;
        try
        {
            dynamic windows = shell.Windows();
            int count = windows.Count;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    dynamic? w = windows.Item(i);
                    if (w is null || Convert.ToInt64((object)w!.HWND) != rootHwnd.ToInt64()) continue;

                    dynamic doc = w!.Document;
                    string folder = (string)doc.Folder.Self.Path;
                    string loc = "";
                    try { loc = (string)w.LocationName; } catch { }

                    var selected = new List<string>();
                    try
                    {
                        dynamic items = doc.SelectedItems();
                        int n = items.Count;
                        for (int j = 0; j < n && j < 500; j++)
                        {
                            string p = (string)items.Item(j).Path;
                            if (File.Exists(p)) selected.Add(p);
                        }
                    }
                    catch { }

                    result.Add(new ShellView(folder, loc, selected));
                }
                catch { /* window closed mid-enumeration, or not a file system view */ }
            }
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
        return result;
    }

    /// <summary>Maps an Explorer display name to a real file. Handles hidden extensions.</summary>
    private static string? FindInFolder(string folder, string displayName, List<string>? preferred = null)
    {
        try
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;

            string exact = Path.Combine(folder, displayName);
            if (File.Exists(exact)) return exact;

            var matches = Directory.EnumerateFiles(folder, displayName + ".*")
                .Where(f => string.Equals(Path.GetFileNameWithoutExtension(f), displayName, StringComparison.OrdinalIgnoreCase))
                .Take(10)
                .ToList();

            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1 && preferred != null)
            {
                // Extensions are hidden and several files share the name (report.pdf / report.docx):
                // if exactly one of them is selected, that is the one the user means.
                var sel = matches.Where(m => preferred.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
                if (sel.Count == 1) return sel[0];
            }
        }
        catch { }
        return null;
    }
}
