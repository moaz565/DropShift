<p align="center">
  <img src="desktop-windows/src/DropShift.Core/Assets/dropshift-icon-1024.png" width="96" alt="DropShift icon" />
</p>

<h1 align="center">DropShift</h1>

<p align="center">
  A lightweight Windows right-click file converter with <strong>zero background processes</strong>.<br/>
  Right-click a file in File Explorer → <strong>Convert with DropShift</strong> → done.
</p>

---

## Why DropShift?

- **Nothing runs in the background:** no tray icon, no Windows service, no startup entry, no scheduled task. Explorer launches `DropShift.Cli.exe`, it converts your files, and it exits.
- **Native Explorer integration:** works under **Show more options** on Windows 11, or directly in the classic menu (`-ClassicMenu`).
- **Drop Window (`--drop`):** drag, drop, or paste (`Ctrl+V`) files from multiple folders and mixed file types at once.
- **Safe by default:** never modifies input files, writes to temp files before moving, respects Rename / Overwrite / Skip policies, and supports Cancel with cleanup.
- **Built for AI workflows:** converts PDFs to token-efficient Markdown + diagram images (or optionally packs all diagrams into a single labeled `diagrams.pdf`).

## Supported Conversions

| Category | Convert to | Engine |
|---|---|---|
| **Images** (`png`, `jpg`, `jpeg`, `webp`, `bmp`, `gif`, `tiff`, `ico`) | PNG, JPG, WebP, ICO (multi-size 16–256), PDF | SkiaSharp / PdfSharpCore (built-in) |
| **PDF** | Images (PNG / JPG zip), Merge, Split, Rotate, Extract pages, Watermark, Plain text (`.txt`, UTF-8 BOM) | PdfSharpCore (built-in) / mutool |
| **PDF (optional)** | Compress PDF (`pdf-compress`) | Ghostscript (detect-only) |
| **PDF for AI (optional)** | Markdown + diagrams (`<name>_for_ai/` with `.md` + PNGs, or `.md` + `diagrams.pdf`) | Python + PyMuPDF4LLM (1-click install in Settings) |
| **Office** (`docx`, `doc`, `rtf`, `odt`, `ppt`, `pptx`, `xls`, `xlsx`) | PDF | MS Office COM → LibreOffice → Mammoth + Edge (`docx` fallback) |
| **DOCX / Markup** (`docx`, `md`, `html`, `txt`) | Markdown, HTML (`docx`), PDF (`md`/`html`/`txt`) | Mammoth / Markdig / ReverseMarkdown / headless Edge |
| **Audio & Video** (`mp4`, `mkv`, `mov`, `avi`, `webm`, `mp3`, `wav`, `flac`, `m4a`, `ogg`, …) | MP3, WAV, FLAC, Compressed MP4, Animated GIF | FFmpeg |

Full per-route verification status: [CONVERSION_MATRIX.md](desktop-windows/docs/CONVERSION_MATRIX.md).

## Quick Start

### Option A: Installer (`.exe`) — Recommended
1. Download **`DropShift-Setup-1.0.0.exe`** from the [Releases](https://github.com/moaz565/DropShift/releases/latest) page.
2. Run it (no admin rights needed—installs to `%LOCALAPPDATA%\DropShift`, bundles the .NET 8 runtime, registers the right-click menu, and adds a Windows **Installed apps** uninstaller).
3. On Windows 11, right-click any supported file → **Show more options** → **Convert with DropShift** (or check the **classic right-click menu** option during setup).

### Option B: Portable Zip
1. Download `DropShift-*-win-x64-self-contained.zip` (or the smaller `DropShift-*-win-x64.zip` if you have .NET 8 Runtime + Desktop Runtime installed) from the **Releases** page.
2. Extract it into `%LOCALAPPDATA%\DropShift` (so `DropShift.Cli.exe`, `DropShift.App.exe`, and `install.ps1` are inside `%LOCALAPPDATA%\DropShift`).
3. Register the right-click menu:
   ```powershell
   powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\DropShift\install.ps1" -SkipBuild
   ```
   Pass `-ClassicMenu` to show the classic menu directly on Windows 11 without **Show more options**.
4. Right-click any supported file → **Convert with DropShift**.

### Option C: Build from Source
**Requirements:** Windows 10/11 (x64) and [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
git clone https://github.com/moaz565/DropShift.git
cd DropShift

# Build, install to %LOCALAPPDATA%\DropShift, and register the Explorer menu
powershell -ExecutionPolicy Bypass -File desktop-windows\windows\install.ps1

# Optional flags:
#   -ClassicMenu     Show the full classic right-click menu on Windows 11 (restarts Explorer)
#   -SelfContained   Bundle the .NET 8 runtime (no desktop runtime needed)
#   -SkipBuild       Re-register the context menu from an existing install
```

Preview registry changes before installing (writes nothing):
```powershell
%LOCALAPPDATA%\DropShift\DropShift.Cli.exe --install-menu --dry-run
```

## Optional Engines

DropShift stays small by detecting external engines rather than bundling them:

| Engine | Used for | Setup |
|---|---|---|
| **Headless Edge / Chrome** | `md` / `html` / `txt` / `docx` → PDF | Preinstalled on Windows 10/11 |
| **FFmpeg** (`Gyan.FFmpeg`) | Audio, video, GIF | Auto-prompted via `winget` on first use (with your approval) |
| **MuPDF mutool** (`ArtifexSoftware.mutool`) | PDF pages → PNG/JPG, PDF → text | Auto-prompted via `winget` on first use (with your approval) |
| **LibreOffice** (`TheDocumentFoundation.LibreOffice`) | Office → PDF | Auto-prompted via `winget` on first use; MS Office COM is detected automatically if installed |
| **Ghostscript** | Compress PDF | Detect-only (install from [ghostscript.com](https://www.ghostscript.com/), then re-run `--install-menu`) |
| **Python + PyMuPDF4LLM** | PDF → Markdown + diagrams | Click **Install PDF to Markdown support** in Settings (skips the Microsoft Store `python.exe` stub automatically) |

Check detected engines:
```powershell
%LOCALAPPDATA%\DropShift\DropShift.Cli.exe --probe
```

## Usage

- **Right-click menu:** select 1 or many files in Explorer → **Convert with DropShift** → pick a quick format or **Convert with options…**.
- **Settings:** run `DropShift.App.exe` to configure menu presets, output folder, conflict policy, multi-select batch window, Windows 11 classic menu, optional engines, and **PDF to Markdown: combine diagrams into one PDF (`diagrams.pdf`)**.
- **Drop Window:** run `DropShift.App.exe --drop` (or click **Open Drop Window** in Settings) to convert files across folders or mixed types.
- **CLI:**
  ```powershell
  DropShift.Cli.exe --to mp3 "video.mp4"
  DropShift.Cli.exe --to pdf-md "lecture.pdf"
  DropShift.Cli.exe --probe
  DropShift.Cli.exe --install-menu --dry-run
  ```

### PDF to Markdown for AI (`pdf-md`)
Converts a PDF into `<name>_for_ai/` containing `<name>.md` and filtered diagrams:
- Keeps `## Slide N` markers and inline references for fallback/formula/scanned pages.
- Deduplicates repeated large images (keeps one copy and links every slide to it).
- Removes only repeated lines located in PDF header/footer coordinate zones (body warnings and titles stay intact).
- Detects stacked-fraction formulas and saves the page image with a verification note.
- Flags individual scanned pages (`page-XX-scanned.png`) even in mixed digital/scanned PDFs.
- **Optional:** enable **Combine diagrams into one PDF (`diagrams.pdf`)** in Settings to output only `<name>.md` and a single labeled `diagrams.pdf` (packed ~1072×1072 px per page, never shrinking or splitting images).

## Uninstall

```powershell
# Complete removal (registry entries, program files, logs, and settings.json)
powershell -ExecutionPolicy Bypass -File desktop-windows\windows\uninstall.ps1

# Keep settings.json and logs
powershell -ExecutionPolicy Bypass -File desktop-windows\windows\uninstall.ps1 -KeepData

# Preview only
powershell -ExecutionPolicy Bypass -File desktop-windows\windows\uninstall.ps1 -WhatIf
```

Engines installed separately via `winget` (FFmpeg, mutool, LibreOffice, Python) and Ghostscript are not removed by the uninstaller.

## Where Files Live

- **Binaries:** `%LOCALAPPDATA%\DropShift\`
- **Logs:** `%LOCALAPPDATA%\DropShift\logs\dropshift-YYYYMMDD.log` (auto-cleaned: 14 days / 20 files max)
- **Settings:** `%APPDATA%\DropShift\settings.json`

## Building Release Binaries & Tests

```powershell
# Run tests
dotnet test desktop-windows\DropShift.sln -c Release

# Build release zip into .\dist\ (add -SelfContained to bundle .NET 8 runtime)
powershell -ExecutionPolicy Bypass -File desktop-windows\windows\build-release.ps1 -SelfContained -Version 1.0.0
```

Pushing a Git tag starting with `v` (e.g. `git tag v1.0.0 && git push --tags`) triggers the GitHub Actions workflow in [.github/workflows/build.yml](.github/workflows/build.yml) to build, run tests, and attach the `.zip` containing the `.exe` builds to a GitHub Release automatically.

## Known Limitations

- **Mixed-type Explorer selections:** Windows keeps the menu visible for mixed files within the same perceived type (e.g. `.png` + `.jpg`, or mixed audio/video). For cross-category selections (e.g. `.png` + `.pdf`), use the Drop Window (`DropShift.App.exe --drop`).
- **Static Explorer verbs:** menu items like **Merge selected PDFs** cannot dynamically hide based on whether 1 vs 2+ PDFs are selected.
- **Framework-dependent builds:** require the .NET 8 Runtime **and** .NET 8 Desktop Runtime unless built with `-SelfContained`.
