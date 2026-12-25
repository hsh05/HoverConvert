<p align="center">
  <img src="src/HoverConvert/Assets/HoverConvert.ico" width="96" alt="HoverConvert icon">
</p>

<h1 align="center">HoverConvert</h1>

<p align="center">
  Convert files right where they are. Hold <kbd>Ctrl</kbd>, nudge the mouse over a file in File Explorer, and pick a format.
</p>

---

<p align="center">
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/demo-dark.gif">
  <img src="docs/images/demo-light.gif" alt="Holding Ctrl over Mountains.png in File Explorer opens a radial menu; picking JPG saves Mountains.jpg next to it">
</picture>
</p>

## Features

- **Ctrl + hover gesture.** Hold <kbd>Ctrl</kbd> by itself and move the mouse a little over any file in File Explorer or on the desktop. A radial menu opens around the file. Ctrl+click, Ctrl+drag, Ctrl+scroll and shortcuts like Ctrl+C never trigger it.
- **Works on selections.** Hover any selected file to convert the whole selection in one batch, with progress and cancel.
- **Keyboard friendly.** Press <kbd>1</kbd>–<kbd>9</kbd>, or use the arrow keys or <kbd>Tab</kbd> and then <kbd>Enter</kbd>. <kbd>Esc</kbd> closes the menu.
- **Never overwrites.** Output goes next to the original. If the name is taken, you get `name (1).ext`.
- **Quiet.** Runs in the tray with small toasts that don't steal focus. Pause it, start it with Windows, or check which optional tools are installed.
- **Respects your setup.** Follows the light/dark theme and accent colour, supports per-monitor DPI and long paths.

## Screenshots

<table>
  <tr>
    <td width="33%">
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/menu-pdf-dark.png">
  <img src="docs/images/menu-pdf-light.png" alt="Radial menu around a PDF with DOCX, MD, TXT, JPG and Compress">
</picture>
    </td>
    <td width="33%">
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/menu-batch-dark.png">
  <img src="docs/images/menu-batch-light.png" alt="Radial menu over four selected pictures, showing 4 files in the center">
</picture>
    </td>
    <td width="33%">
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/missing-tool-dark.png">
  <img src="docs/images/missing-tool-light.png" alt="Toast saying PDF needs LibreOffice, with buttons to copy the install command or install now">
</picture>
    </td>
  </tr>
  <tr>
    <td align="center">PDF to Word, Markdown, text or JPG</td>
    <td align="center">A whole selection at once</td>
    <td align="center">Tells you when a tool is missing</td>
  </tr>
</table>

## Supported conversions

| From | To | Needs |
|---|---|---|
| PNG, JPG, WebP, GIF, BMP, TIFF | PNG, JPG, WebP, GIF, BMP, TIFF, ICO | nothing (built in) |
| PNG, JPG, WebP, GIF, BMP, TIFF | PDF (multi-page TIFFs keep their pages) | nothing (built in) |
| PDF | JPG (several pages go into a folder) | nothing (built in) |
| PDF, PNG, JPG, WebP, GIF, BMP, TIFF | **Compress**: smaller file, same format | nothing (built in) |
| PDF | TXT, Markdown | nothing (built in) |
| PDF | DOCX (editable, keeps the layout) | nothing (built in) |
| Markdown | PDF | Microsoft Edge (part of Windows) |
| DOC, DOCX, ODT, RTF, TXT, PPT(X), XLS(X), ODP, ODS | PDF | LibreOffice |
| DOC, RTF, ODT, TXT | DOCX | LibreOffice |
| Markdown, HTML, EPUB | DOCX | Pandoc |
| DOCX, ODT, RTF, HTML, EPUB, PPTX, XLSX | Markdown | Pandoc |
| DOCX, ODT, RTF, HTML, EPUB, Markdown | TXT | Pandoc |
| DOCX, ODT, EPUB, Markdown | HTML | Pandoc |
| MP3, WAV, FLAC, M4A, OGG, … | MP3, M4A, FLAC, WAV, OGG | FFmpeg |
| MP4, MKV, MOV, WebM, AVI, … | MP4, MKV, WebM, MP3 (audio), GIF | FFmpeg |

**Compress** saves a copy named `name (compressed).ext`, or nothing if that wouldn't be smaller. Image dimensions stay the same.
JPG, WebP, BMP, GIF and opaque PNG lose some quality or colors, and photo metadata such as date and location is dropped. TIFF and transparent PNG are lossless.
In PDFs, only the pictures are re-encoded (and scaled down if larger than 2000 px). Text stays text. Animated images and signed or password-protected PDFs are refused.

PDF to Word rebuilds ordinary paragraphs, tables and columns; nothing becomes a text box. Scanned pages have no text to rebuild, so they're added as pictures (there is no OCR). Charts are kept as pictures too. A font that isn't installed is replaced by a similar one, which can shift a few lines.

Options that need a missing tool still show in the menu, greyed out and labelled *Needs …*. Clicking one offers to copy or run the install command. Tools are found on `PATH`, in their standard install folders, and in winget/scoop/choco shims. A tool you install while HoverConvert is running is picked up without a restart.

### Optional tools

```powershell
winget install TheDocumentFoundation.LibreOffice
winget install JohnMacFarlane.Pandoc
winget install Gyan.FFmpeg
```

## Install

1. Download `HoverConvert.exe` from the [Releases](../../releases) page. It is a self-contained build, so no .NET install is needed.
2. Run it. An icon appears in the tray and a short welcome tip is shown.
3. Optionally, turn on **Start with Windows** from the tray menu.

Requires Windows 10 (version 1809 or later) or 11 (x64).

## Use it inside Covebar

[Covebar](https://github.com/hsh05/Covebar) can run HoverConvert as one of its features: turn it on in Covebar's *Settings › Add-ons*. Covebar downloads the release exe and starts it with `--hosted`. In that mode there is no tray icon, and HoverConvert stops when Covebar turns it off or closes, after finishing any running conversion. If the standalone app is already running, that copy keeps working and the hosted one doesn't start.

The host keeps the process's standard input open and can send `howto`, `tools` or `licenses`, one per line. Closing the pipe stops HoverConvert. Exit code 3 means another copy was already running.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build HoverConvert.sln -c Release
dotnet test --solution HoverConvert.sln -c Release
dotnet run --project src/HoverConvert -c Release
```

To publish a single self-contained exe:

```powershell
dotnet publish src/HoverConvert -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## Project layout

```
src/HoverConvert/
  App.xaml(.cs)          startup, single instance, gesture → menu → job
  HostLink.cs            connection to an app that runs HoverConvert as a feature
  InputHook.cs           low-level keyboard/mouse hooks on their own thread
  ExplorerHelper.cs      finds the file (and selection) under the cursor
  StaWorker.cs           STA thread for UI Automation / Shell COM calls
  TrayIcon.cs, Settings.cs, Log.cs, Native.cs
  Conversion/            catalog of options, converters, tool discovery, job runner
  UI/                    radial menu, toasts, theme
tests/HoverConvert.Tests/  xUnit v3 tests for the catalog and converters
tools/make-icon.ps1        regenerates the app icon
```

## Troubleshooting

- **The menu doesn't open.** Check that HoverConvert isn't paused in the tray menu. Hold Ctrl *alone*, without pressing anything else, and move the mouse a little. Apps running as administrator can't be hooked from a normal-privilege process.
- **Something failed.** The error toast has *Copy details*. Logs are in `%LOCALAPPDATA%\HoverConvert` (tray → *Open log folder*).

## Privacy

Files are converted on your PC. HoverConvert has no telemetry, never uploads your files, and makes no network requests of its own. Two things can go online through other programs:

- **Install now** runs winget, which downloads the tool you chose.
- Pandoc, LibreOffice or FFmpeg may fetch remote content that a file refers to, such as web images when Pandoc creates HTML.

## License

[MIT](LICENSE). Third-party components:
[SkiaSharp](https://github.com/mono/SkiaSharp) (MIT),
[PdfPig](https://github.com/UglyToad/PdfPig) (Apache-2.0),
[PDFsharp](https://github.com/empira/PDFsharp) 6.2.4 (MIT) and the Windows SDK for .NET.
The release exe also includes the .NET and Windows Desktop runtimes. All license texts are in
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt), which is also built into the app (tray → *Licenses*).
LibreOffice, Pandoc and FFmpeg are not bundled. They run as separate programs, if you install them.
