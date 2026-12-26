# STATUS (post-M7 — Feature 2: pdf-text target added)

Windows: 10.0.26300 (Windows 11)   .NET SDK: 8.0.428   Date: 2026-12-02

## Feature 2 — New target "pdf-text" (PDF to plain text)

**Engine:** mutool (`mutool draw -F text -o out.txt in.pdf`) — already installed (1.28.5).

**Implemented:**
- Added `pdf-text` target to `FormatRouter.Targets` (label: "PDF to text (.txt)", output: `.txt`, no suffix).
- Added `DispatchAsync` case in `ConversionEngine`:
  - Uses `ArgumentList`, writes to temp file, moves into place per conflict policy.
  - Saves as **UTF-8 with BOM** so Notepad shows Arabic correctly.
  - Detects scanned/image-only PDFs: if output contains only page markers + whitespace, fails with clear message: "No text found. This PDF looks scanned; OCR is not supported."
  - Missing mutool triggers existing winget Yes/No prompt.
- Menu: automatically appears for `.pdf` files via `ContextMenuRegistrar` (uses `FormatRouter.GetValidTargets`).
- `CONVERSION_MATRIX.md` updated with new row.

**Tested:**
| Input | Result |
|-------|--------|
| `simple-3pages.pdf` (3 pages, text) | **OK** — 3 pages extracted in order, page markers preserved, 74 ms |
| `arabic-from-docx.pdf` (LibreOffice-generated, Arabic + English) | **OK** — Arabic text correct (RTL order), mixed English preserved, UTF-8 BOM confirmed (`EF BB BF`) |
| `scanned-like-large.pdf` (image-only, 9 MB) | **FAIL (expected)** — "No text found. This PDF looks scanned; OCR is not supported." |

**Build & Test:**
- `dotnet build desktop-windows/DropShift.sln -c Release` → Build succeeded. 0 Warning(s) 0 Error(s).
- `dotnet test desktop-windows/DropShift.sln -c Release --no-build` → Passed! **74/74** tests.
- `--install-menu --dry-run` → Summary: 38 extensions, 46 key trees to delete, 4 values to delete, **471 keys to create**, **809 values to create** (new target adds keys for `.pdf`).

**VERIFIED:** `install.ps1` re-run completed; registry shows `05_pdf-text` under `HKCU\Software\Classes\SystemFileAssociations\.pdf\shell\DropShift\shell`; installed CLI converts `simple-3pages.pdf` (78 ms) and fails scanned PDF with correct message.

---

# STATUS (post-M7 — docx → PDF engine verification & CONVERSION_MATRIX fix)

Windows: 10.0.26300 (Windows 11)   .NET SDK: 8.0.428   Date: 2026-12-02

## Feature 1 — docx → PDF verification (LibreOffice used, matrix corrected)

**LibreOffice status:** Installed (26.8.3.1), detected, and **used** for docx → PDF on this PC.

**Tested files:** `table-image.docx` (table + embedded image), `arabic.docx` (Arabic RTL + mixed English).

**Results:**
- `table-image.docx` → PDF: 1 page, table text extracted correctly ("Cell A1", "Cell B1", "Cell A2", "Cell B2"), 1 embedded image present (160×120 Flate), LibreOffice (headless) engine reported.
  - First run: **5,396 ms** (cold LibreOffice start)
  - Second run: **1,414 ms** (LibreOffice already running)
- `arabic.docx` → PDF: 1 page, Arabic text correct and in reading order ("مرحبا بالعالم، هذا مستند اختبار باللغة العربية"), mixed English/Arabic preserved, LibreOffice (headless) engine reported.
  - First run (warm): **1,419 ms**

**Engine order confirmed:** Office COM → LibreOffice → Mammoth + Edge headless (fallback). Code already implements this; no changes needed.

**CONVERSION_MATRIX.md updated:** Fixed row for `docx → pdf` to show correct engine order and verification status. No other rows were stale (the `doc/rtf/odt/ppt/pptx/xls/xlsx` row already correctly showed Office COM → LibreOffice).

**Built & Tested:**
- `dotnet build desktop-windows/DropShift.sln -c Release` → Build succeeded. 0 Warning(s) 0 Error(s).
- `dotnet test desktop-windows/DropShift.sln -c Release --no-build` → Passed! **74/74** tests.

---

# STATUS (Part 2 + Part 3 ready for review; Part 1 Step A awaiting pymupdf4llm install approval)

Windows: 10.0.26300 (Windows 11)   .NET SDK: 8.0.428   Date: 2026-12-26

## Part 1 Step B — PDF to Markdown (`pdf-md`, detect-only `PyMuPDF4LLM`)
- **Added (uncommitted, awaiting review):**
  - `src/DropShift.Core/Assets/pdf_to_md.py` (embedded as `<EmbeddedResource>` in `DropShift.Core.csproj` so `PublishSingleFile` works with zero loose files).
  - `EngineManager.ResolvePdfMdPython()` / `RequirePdfMdPython()` (detect-only; never installs Python or pip packages; supports optional `UserPreferences.PdfMdPythonPath`).
  - `FormatRouter` target `pdf-md` (`"PDF to Markdown (.md + diagrams)"`, suffix `_for_ai`), hidden in `ContextMenuRegistrar`, `OptionsWindow`, and `DropWindow` when `pymupdf4llm` is not detected.
  - `ConversionEngine.RunPdfMdAsync`: writes UTF-8 `<stem>.md` + flat `page-XX-fig-Y.png` images into `<stem>_for_ai`, prepends attachment instruction when images exist, filters exact duplicates (SHA-256 `≥ 3` occurrences) and tiny/thin strips (`w < 80` or `h < 60`), removes dropped links from `.md`, falls back to full-page `page-XX-full.png` when non-duplicate non-strip crops on a page were dropped as tiny (caught **page 18** with **0** extra false positives), fails cleanly on scanned PDFs, supports progress (`PROGRESS:`), Cancel (no partial folder), 5-min timeout, and `Rename`/`Overwrite`/`Skip` without deleting unrelated user files.
  - `DropShift.Cli/Program.cs`: opens `<stem>_for_ai` in Explorer on completion and shows image count (warns if `> 15`).
- **Built & Tested:**
  - `dotnet build desktop-windows/DropShift.sln -c Release` → `0` warnings, `0` errors.
  - `dotnet test desktop-windows/DropShift.sln -c Release --no-build` → **76/76 passed** (incl. new `PdfMdTests`: Lecture 3 end-to-end with 12 images + `page-18-full.png`, `Rename` preserving `keep-me.txt`, Cancel leaving no partial folder, scanned PDF rejection, and hiding `pdf-md` when `pymupdf4llm` is absent).
- **Verified `Lecture-03-Slides.pdf` image sizes (150 DPI, all razor-sharp & readable, ~7,800 total Markdown tokens vs ~60,606 PDF tokens — ~87% saved, rough estimate):** `page-08-fig-1.png` (`833×280`), `page-12-fig-1.png` (`570×96`), `page-12-fig-2.png` (`547×101`), `page-15-fig-1.png` (`322×203`), `page-18-full.png` (`945×532`, fallback), `page-22-fig-1.png` (`191×133`), `page-26-fig-1.png` (`345×153`), `page-31-fig-1.png` (`522×309`), `page-33-fig-1.png` (`371×351`), `page-34-fig-1.png` (`632×313`), `page-36-fig-1.png` (`375×272`), `page-36-fig-2.png` (`374×272`).
- **UNVERIFIED:** Second lecture PDF from a different course (awaiting file from user).

## Part 2 — Adaptive batch window (`BatchCollector.cs`)
- Changed `BatchCollector.JoinOrLeadAsync` to wait `initialQuietMs = 200` ms before the first sibling connects, then `quietMs` (`BatchWindowMs`, default `400` ms) between subsequent siblings. Saved `settings.json` unchanged.
- `dotnet build` (`0` warnings/errors), `dotnet test` (**74/74 passed**).
- Stress tests (`--to png`, `photo.jpg`):
  - `1` file (idle): `1/1`, `0` dups, `1` leader (`batchMs=269 ms`).
  - `20` files (idle): `20/20`, `0` dups, `1` leader (0 splits).
  - `100` files (idle): `100/100`, `0` dups, `1` leader (0 splits).
  - `20` files (all CPU cores 100%): `20/20`, `0` dups, `1` leader (0 splits).
  - `100` files (all CPU cores 100%): `100/100`, `0` dups, `1` leader (0 splits).

## Part 3 — Timing logs & ReadyToRun benchmark
- Added `TIMING` log line in `DropShift.Cli/Program.cs` (`settingsMs`, `batchMs`, `convertMs`, `totalMs`).
- Enabled `-p:PublishReadyToRun=true` in `windows/install.ps1`.
- 15-run median benchmark (`--to png photo.jpg`):
  - Without ReadyToRun (`13.0 MB`): wall median `1,027 ms` (`min=1,018`, `max=1,135`), `total_med=289 ms` (`settings_med=37 ms`, `batch_med=220 ms`, `convert_med=32 ms`).
  - With ReadyToRun (`25.2 MB`): wall median `1,027 ms` (`min=1,016`, `max=1,102`), `total_med=284 ms` (`settings_med=36 ms`, `batch_med=220 ms`, `convert_med=25 ms`).

---

# STATUS (post-M7 — app icon)

Windows: 10.0.26300 (Windows 11)   .NET SDK: 8.0.428   Date: 2026-12-02

## Post-M7 — Application and window icon

**Changes:**
- Copied `dropshift.ico` and `dropshift-icon-1024.png` into `desktop-windows/src/DropShift.Core/Assets/` without modifying/redrawing them.
- Set `<ApplicationIcon>..\DropShift.Core\Assets\dropshift.ico</ApplicationIcon>` in `DropShift.Cli.csproj` and `DropShift.App.csproj`.
- Added `AvaloniaResource` for `Assets\dropshift.ico` in `DropShift.App.csproj` and set `Icon="avares://DropShift.App/Assets/dropshift.ico"` on `SettingsWindow.axaml`, `OptionsWindow.axaml`, and `DropWindow.axaml`.
- Set `ProgressForm.Icon` and `Ui` dialog owner `Icon` via `Icon.ExtractAssociatedIcon(Environment.ProcessPath!)` in `DropShift.Cli`.
- Verified `ContextMenuRegistrar` `Icon` registry value remains `"%LOCALAPPDATA%\DropShift\DropShift.Cli.exe",0`.

**Built & Tested:**
- `dotnet build desktop-windows/DropShift.sln -c Release` → Build succeeded. 0 Warning(s) 0 Error(s).
- `dotnet test desktop-windows/DropShift.sln -c Release --no-build` → Passed! **74/74** tests in `DropShift.Core.Tests`.
- `install.ps1` → published both `DropShift.Cli.exe` (`ExtractAssociatedIcon` = `32x32`) and `DropShift.App.exe` (`ExtractAssociatedIcon` = `32x32`) to `%LOCALAPPDATA%\DropShift\`.
- Verified `SettingsWindow`, `DropWindow` (`--drop`), and `OptionsWindow` (`--options`) all open and close cleanly (`LEFTOVER=0`), and restarted `explorer.exe` (`EXPLORER_ALIVE=True`) to refresh the Windows icon cache.

---

# STATUS (post-M7 — Drop Window, Show in folder, per-target options, log cleanup, mixed-type menu)

Windows: 10.0.26300 (Windows 11)   .NET SDK: 8.0.428   Date: 2026-12-02

## Post-M7 — New features & mixed-selection fix

**Built & Tested:**
- `dotnet build desktop-windows/DropShift.sln -c Release` → Build succeeded. 0 Warning(s) 0 Error(s).
- `dotnet test desktop-windows/DropShift.sln -c Release --no-build` → Passed! **74/74** tests in `DropShift.Core.Tests` (incl. `ContextMenuRegistrarTests` perceived-type tests and `LogAndSettingsTests`).

**Implemented & Verified:**
1. **Mixed-selection Explorer menu (`ContextMenuRegistrar`):** Added `HKCU\Software\Classes\SystemFileAssociations\{image,audio,video}\shell\DropShift` (with `MultiSelectModel=Player` and cleanup in `BuildRemovePlan`). Verified `IMG_PERCEIVED=True`, `AUD_PERCEIVED=True`, `VID_PERCEIVED=True` after `install.ps1`.
2. **Drop Window (`DropWindow.axaml/.cs`, `DropShift.App.exe --drop`, and "Open Drop Window" in `SettingsWindow`):** Supports drag-and-drop, **Add files…**, `Ctrl+V` paste, per-file remove/clear, dynamic common targets across mixed types/folders, per-target options, custom output folder, progress/Cancel, and **Show in folder**. Verified `DropShift.App.exe --drop` launches and closes cleanly (`0` leftover processes). *(Note: interactive mouse drag-and-drop from Explorer is not automated in headless CLI tests.)*
3. **"Show in folder" on slow CLI jobs (`ProgressForm.cs`, `Program.cs`):** Added **Show in folder** button on completion (`explorer.exe /select,"<output>"`).
4. **Remember last options per target (`UserPreferences.LastOptionsByTarget`, `SettingsStore.cs`, `OptionsWindow.axaml.cs`, `DropWindow.axaml.cs`):** Saves and restores per-target options case-insensitively (verified via unit test).
5. **Log cleanup (`Log.CleanupOldLogs`):** Automatically prunes `dropshift-*.log` older than 14 days or beyond 20 files on first log write (verified via unit test).

---

# STATUS (post-M7 — uninstall default verified)

Windows: 10.0.26300 (Windows 11)   .NET SDK: 8.0.428   Date: 2026-12-02

## Post-M7 — Default uninstall removes all DropShift data (`-KeepData` to preserve)

**Handoff vs repo:** Applied the user-approved `windows/uninstall.ps1` and `README.md` update so default `uninstall.ps1` removes everything DropShift created (`HKCU` context-menu keys, `%LOCALAPPDATA%\DropShift` including `logs\`, and `%APPDATA%\DropShift` including `settings.json`), while `-KeepData` preserves `settings.json` and `logs\`. Kept `Get-DropShiftProcesses` intact.

**Ran:**
- `windows/uninstall.ps1 -WhatIf` → previewed removal of `HKCU DropShift context-menu keys`, `%LOCALAPPDATA%\DropShift`, and `%APPDATA%\DropShift` with 0 changes.
- `windows/uninstall.ps1 -KeepData` → `DropShift.Cli.exe` removed (`False`), `settings.json` kept (`True`), `logs\` kept (`True`), `reg query HKCU\Software\Classes\SystemFileAssociations\.pdf\shell` returned `0` DropShift keys.
- `windows/install.ps1` → reinstalled, then `windows/uninstall.ps1` (default) → `%LOCALAPPDATA%\DropShift` removed (`False`), `%APPDATA%\DropShift` removed (`False`), `0` DropShift registry keys, `0` leftover `DropShift*` processes.
- `windows/install.ps1` → final reinstall verified (`DropShift.Cli.exe` and `DropShift.App.exe` present).

**Works:** `uninstall.ps1` default (full removal), `uninstall.ps1 -KeepData` (preserves settings/logs), `uninstall.ps1 -WhatIf`, `install.ps1`, `0` leftover processes/keys.

**Decisions changed:** `uninstall.ps1` uses `-KeepData` (default removes everything) instead of `-RemoveData` (default kept data).

---

# STATUS (after M6+M7 — fidelity, latency, clean uninstall)

Windows: 10.0.26300 (Windows 11)   .NET SDK: 8.0.428   Date: 2026-12-02

## M6+M7 — Fidelity, latency, clean uninstall

**Handoff vs repo:** Verified E3, E6, and `uninstall.ps1` on Windows 11, and added `README.md`.

**Built & Tested:**
- `dotnet test desktop-windows/DropShift.sln -c Release` → Passed! **71/71** tests in `DropShift.Core.Tests`.

**Experiments:**
- **E3 (Start-up latency, 3 runs of `--to png photo.jpg` including 400 ms `BatchCollector`):**
  - `framework-dependent`: **12.9 MB**, `[1308, 1168, 1024]` ms (avg **1,167 ms**) — kept as default.
  - `ReadyToRun`: **25.2 MB**, `[1087, 1129, 1014]` ms (avg **1,077 ms**).
  - `SelfContained`: **151.1 MB**, `[6189, 3536, 1018]` ms (avg **3,581 ms**).
- **E5 (Office COM / LibreOffice):** Microsoft Office COM is not installed on this PC (untested live; `PdfExporter.cs` inspected: opens `ReadOnly` and quits only an Office instance DropShift started). LibreOffice 26.8.3.1 verified in M4 on `presentation.pptx` and `spreadsheet.xlsx`.
- **E6 (Headless Edge while a normal Edge window is open):** Normal Edge window (`--new-window about:blank`) stayed alive before and after; `arabic.docx` (`28,801` B), `table.md` (`35,493` B), and `with-image.html` (`40,575` B) all exited `0` with `0` leftover `dropshift-*` temp dirs.

**Uninstall & Re-install:** *(Superseded by Post-M7 entry above — `uninstall.ps1` now removes everything by default and uses `-KeepData` to preserve `settings.json` and `logs\`.)*

**Works:** All verified routes in `docs/CONVERSION_MATRIX.md`, E3/E6, `uninstall.ps1` in both modes, `README.md`, `0` leftover processes.

**Broken / not verified:**
- `pdf-compress` with Ghostscript present (`UNVERIFIED` — Ghostscript not installed on this PC).
- Live MS Office COM with Mark-of-the-Web / already-open Word/PowerPoint (`UNVERIFIED` — MS Office not installed on this PC).

---

# STATUS (after M5 — Avalonia settings and options window)

**Handoff vs repo:** No code changes needed beyond M4's `OptionsWindow` Ghostscript gating; verified `DropShift.App.exe` live on Windows 11.

**Built:**
- `powershell -ExecutionPolicy Bypass -File desktop-windows/windows/install.ps1` → Published `DropShift.Cli.exe` and `DropShift.App.exe` to `%LOCALAPPDATA%\DropShift\` and registered the updated Explorer menu.

**Ran:**
- `DropShift.App.exe` (`SettingsWindow`) → launched cleanly (`running=True`), closed cleanly (`closed=True`), `0` leftover `DropShift*` processes.
- `DropShift.App.exe --options` with **3 concurrent** processes (`photo.jpg`, `transparent.png`, `webp.webp`) → `BatchCollector` collapsed all 3 into **1** `OptionsWindow` (`Alive Options windows count=1`), closed cleanly with `0` leftover `DropShift*` processes.
- Registry check after `install.ps1`:
  - `.pdf\shell\DropShift\shell`: `00_options, 01_pdf-pages-png, 02_pdf-pages-jpg, 03_pdf-split, 04_pdf-rotate, 05_pdf-merge` (`pdf-compress` and `preset-pdf-email` hidden while Ghostscript is absent).
  - `.mp4\shell\DropShift\shell`: `00_options, 01_mp3, 02_wav, 03_flac, 04_gif, 05_preset-mp3-320, 06_preset-video-small`.
- Classic Windows 11 menu toggle (`install.ps1 -ClassicMenu`) → `HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32` created (`True`), then restored to default (`False`); `SettingsWindow.OnSaveClick` calls `ContextMenuRegistrar.SetClassicWindows11Menu(bool)` directly.
- Code inspection of `SettingsWindow.axaml.cs` & `OptionsWindow.axaml.cs`: `SettingsWindow` saves `settings.json`, calls `ContextMenuRegistrar.SetClassicWindows11Menu` + `ContextMenuRegistrar.Apply` (respecting `HiddenTargets` and `EnabledInMenu`), and calls `EngineManager.ProbeAll()`; `OptionsWindow` toggles only the control rows matching the selected target (`AudioBitrateRow`, `VideoRow`, `ImageRow`, `PdfCompressRow`, `PdfDpiRow`, `PageRangeRow`, `WatermarkRow`).

**Works:** `SettingsWindow`, single-instance multi-file `OptionsWindow` (`--options`), target-specific option visibility, classic-menu toggle, live engine status, `0` leftover processes.

**Broken / not verified:** Interactive GUI clicking inside Avalonia `SettingsWindow` (Save button) was verified by code inspection + `install.ps1` parity; `pdf-compress` with Ghostscript present remains `UNVERIFIED`.

---

# STATUS (after M4 — errors, progress, cancel, winget)

**Handoff vs repo:** Implemented deltas 3–5 + mutool/detect-only Ghostscript changes, installed approved winget engines (`ArtifexSoftware.mutool` 1.28.5, `Gyan.FFmpeg` 9.1, `TheDocumentFoundation.LibreOffice` 26.8.3.1), and unhid all verified routes (`HiddenTargets = new()`, with `pdf-compress` dynamically gated by Ghostscript detection).

**Built:**
- `dotnet build desktop-windows/DropShift.sln -c Release --no-restore` → Build succeeded. 0 Warning(s) 0 Error(s).
- `dotnet test desktop-windows/DropShift.sln -c Release --no-build` → Passed! **71/71** tests in `DropShift.Core.Tests`.

**Ran:**
- `winget show` → `Gyan.FFmpeg` (9.1, portable zip, `--silent`), `TheDocumentFoundation.LibreOffice` (26.8.3.1, msi, `--silent`), `ArtifexSoftware.mutool` (1.28.5, portable zip, `--silent`), `ArtifexSoftware.GhostScript` (not in winget catalog).
- Missing-engine flow (`DropShift.Cli.exe --to pdf presentation.pptx` → Yes on winget prompt) → `TheDocumentFoundation.LibreOffice` 26.8.3.1 installed via winget; raised `DefaultWingetTimeout` from 5 min to 10 min after observing the ~350 MB MSI download+install took ~5m 02s.
- LibreOffice routes: `presentation.pptx` → `presentation.pdf` (12,492 B), `spreadsheet.xlsx` → `spreadsheet.pdf` (14,751 B), both exit `0`.
- FFmpeg 9.1 routes: `sample.mp3` → `wav` (exit `0`), `sample.wav` → `flac` (exit `0`), `sample70.mp4` → `mp3` (exit `0`, 1,681,493 B), `mp4-compressed` (exit `0`, 1,457,000 B), `gif` (exit `0`, 13,580,427 B).
- **E7 (ffmpeg progress) & Cancel:** Ran 1080p 70s `mp4-compressed` job; `ProgressForm` progress bar updated smoothly via `stderr` `time=` parsing (`pos=0` → `27` → `41`); clicking **Cancel** exited `DropShift.Cli.exe` (`exit=1`), killed child `ffmpeg.exe` (`childLeft=0`), and removed `*.part-*` (`partsLeft=0`).
- **Error dialogs + log path:**
  - Read-only folder (`icacls /deny`) → failure dialog shown (`1 of 1 failed:`), `Log: ...\dropshift-*.log` present, exit `1`.
  - Locked file (`FileShare.None`) → failure dialog shown (`1 of 1 failed:`), `Log: ...\dropshift-*.log` present, exit `1`.
  - Encrypted PDF (`encrypted.pdf`) → verified in M1 (`T22`).
  - `pdf-compress` without Ghostscript → `Install Ghostscript from ghostscript.com to enable PDF compression.` (no winget prompt).

**Works:** All FFmpeg, mutool, LibreOffice, Edge, PdfSharpCore, and SkiaSharp routes; E7 progress + Cancel cleanup; `"N of M failed"` error dialogs with log path; registry `PATH` refresh.

**Broken / not verified:**
- `pdf-compress` with Ghostscript **present** → **UNVERIFIED** (Ghostscript not installed on this PC).
- M5 (`DropShift.App` Settings/Options UI) and M6/M7 (`E3`, `E5`, `E6`, `uninstall.ps1`).

**Decisions changed:**
- `EngineManager.DefaultWingetTimeout`: raised from 5 minutes to 10 minutes because `TheDocumentFoundation.LibreOffice` MSI download+install took slightly over 5 minutes.

---

## M4 — mutool + Ghostscript engine changes

**Handoff vs repo:** Implemented the mutool + detect-only Ghostscript change request:
- `pdf-pages-png` and `pdf-pages-jpg` now use `mutool` (`ArtifexSoftware.mutool`), with `pdf-pages-jpg` rendering PNG via `mutool draw` and converting to JPG via SkiaSharp (since `mutool` 1.28.5 does not support JPG raster output directly).
- `pdf-compress` keeps Ghostscript as a **detect-only** optional engine; DropShift never offers or runs `winget install` for it.
- `ResolveGhostscript()` probes in order: manual override -> `gswin64c.exe` on PATH -> `%ProgramFiles%\gs\gs*\bin\gswin64c.exe` (newest version) -> `HKLM\SOFTWARE\Artifex\GPL Ghostscript`.
- Also includes `ANTIGRAVITY_HANDOFF.md` (§4, §5), `docs/CONVERSION_MATRIX.md`, `OptionsWindow.axaml.cs`, `uninstall.ps1`, and `README.md` updates present in the working tree.

**Built:**
- `dotnet build desktop-windows/DropShift.sln -c Release --no-restore` → Build succeeded. 0 Warning(s) 0 Error(s).
- `dotnet test desktop-windows/DropShift.sln -c Release --no-build` → Passed! **71/71** tests in `DropShift.Core.Tests` (including `EngineManagerTests` and `PdfRasterizeTests` with `mutool`).

**Ran:**
- `winget show --id ArtifexSoftware.mutool -e` → Version `1.28.5`, Publisher `Artifex Software`, Installer Type `portable (zip)`.
- `winget show --id ArtifexSoftware.GhostScript -e` → `No package found matching input criteria.`
- `winget install --id ArtifexSoftware.mutool -e --silent --accept-package-agreements --accept-source-agreements` → installed `1.28.5`; verified `mutool draw -h` supports `png` (not `jpg`).
- `DropShift.Cli.exe --to pdf-pages-png` and `--to pdf-pages-jpg` on 1-page (`printed-from-browser.pdf`) and 3-page (`simple-3pages.pdf`) fixtures → exit `0`, 1 and 3 page entries respectively, inputs untouched.
- `DropShift.Cli.exe --install-menu --dry-run` (with GS absent) → `pdf-compress` and `preset-pdf-email` hidden.
- `DropShift.Cli.exe --to pdf-compress` (with GS absent) → failed cleanly with `Install Ghostscript from ghostscript.com to enable PDF compression.` (no winget prompt).

**Works:** `pdf-pages-png`, `pdf-pages-jpg` (via `mutool` 1.28.5 + SkiaSharp), Ghostscript absent detection & menu hiding, clear error message on direct `pdf-compress` invocation.

**Broken / not verified:**
- `pdf-compress` with Ghostscript **present** → **UNVERIFIED** (Ghostscript not installed on this PC).

**Decisions changed:**
- Ghostscript: changed from "interactive winget fallback" to "detect-only, never installed via winget".
- `pdf-pages-png` / `pdf-pages-jpg`: changed from Ghostscript to `mutool` (`ArtifexSoftware.mutool`).
- `pdf-compress`: stays Ghostscript, detect-only, hidden unless Ghostscript is detected.
- No new NuGet packages added.

**Proposals (out of scope):** —

---

# STATUS (after M2+M3 — Right-click menu + Multi-select)

Windows: 10.0.26300 (Windows 11)   .NET SDK: 8.0.428   Date: 2026-12-02

## M2+M3 — Right-click menu registration & multi-select

**Handoff vs repo:** Implemented known delta #2 (`--install-menu --dry-run` in `ContextMenuRegistrar.cs` and `Program.cs`), added 4 unit tests in `tests/DropShift.Core.Tests/ContextMenuRegistrarTests.cs` (61 tests total), and installed to `%LOCALAPPDATA%\DropShift`.

**Built:**
- `dotnet build desktop-windows/DropShift.sln -c Release` → Build succeeded. 0 Warning(s) 0 Error(s).
- `dotnet test desktop-windows/DropShift.sln -c Release` → Passed! 61/61 tests in `DropShift.Core.Tests`.
- `powershell -ExecutionPolicy Bypass -File desktop-windows/windows/install.ps1` → Published `DropShift.Cli.exe` and `DropShift.App.exe` to `%LOCALAPPDATA%\DropShift\` and registered 38 extensions in `HKCU`.

**Ran:**
- `DropShift.Cli.exe --install-menu --dry-run` → exited 0; printed 38 extensions, 43 key trees to delete (38 `SystemFileAssociations` + 5 legacy trees), 4 legacy `OpenWithProgids` values to delete, 266 keys to create, 494 values to create (0 registry writes).
- `install.ps1` + HKCU registry verification → all 38 `HKCU\Software\Classes\SystemFileAssociations\.<ext>\shell\DropShift` keys present with `MUIVerb="Convert with DropShift"`, `SubCommands=""`, `Icon`, `MultiSelectModel="Player"` on parent and every child verb; legacy `HKCU\Software\Classes\*\shell\DropShift` absent.
- E1 & E4 stress test via `%LOCALAPPDATA%\DropShift\DropShift.Cli.exe`:
  - `1` `.jpg` → `png`: 1 launch, 924 ms, 1 output, 0 leftover PIDs/pipes/`*.part-*`/`dropshift-*`.
  - `2` `.jpg` → `png`: 2 launches, 608 ms, 2 outputs, 0 leftovers.
  - `15` `.jpg` → `png`: 15 launches, 768 ms, 15 outputs, 0 leftovers.
  - `20` `.jpg` → `png`: 20 launches, 821 ms, 20 outputs, 0 leftovers.
  - `50` `.jpg` → `png`: 50 launches, 1260 ms, 50 outputs, 0 leftovers.
  - `100` `.jpg` → `png`: 100 simultaneous launches, 2017 ms, 100 outputs (0 dropped, 0 duplicated), 0 leftovers.
  - `3` PDFs (`doc10.pdf`, `doc2.pdf`, `doc1.pdf` launched in reverse order) → `pdf-merge`: 1 output (`doc1-merged.pdf`), 0 leftover PIDs.
  - Single-invocation multi-path (`--to png m1.jpg m2.jpg m3.jpg`): exit 0, 1024 ms, 3 outputs.

**Experiments:**
- **E1 (Multi-select):** `BatchCollector` (`BatchWindowMs = 400`, 50 ms retry loop, 5000 ms join / 6000 ms maxTotal) handled 1..100 simultaneous single-path launches with 0 dropped and 0 duplicated files. Per Windows shell rules, `MultiSelectModel=Document` hides static verbs above 15 items; `MultiSelectModel=Player` (set on parent + all child verbs) allows up to 100 items. Mixed-extension selections (e.g. `.png` + `.jpg`) do not share a single `SystemFileAssociations\.<ext>` key in Explorer.
- **E2 (Menu placement):** Registry structure verified in `HKCU\Software\Classes\SystemFileAssociations\.<ext>\shell\DropShift` (Windows 11 shows under "Show more options" unless `-ClassicMenu` is used). Interactive Explorer UI click verification is in the manual checklist below.
- **E4 (Nothing left behind):** Verified by launched PIDs, `\\.\pipe\*DropShift*`, `*.part-*`, and `%TEMP%\dropshift-*` across all E1 runs — 0 leftovers.

**Decisions changed:**
- **Known delta #6:** Keep `BatchCollector` always (do not skip when `files.Count > 1`). E1 shows `%1` command-line verbs launch 1 process per file, and keeping `BatchCollector` handles both multi-process Explorer launches and single-invocation multi-path calls safely. No tuning of `BatchWindowMs` or pipe retries needed.

**Works:** `--install-menu --dry-run`, `install.ps1`, 38-extension HKCU cascading verb registration with `MultiSelectModel=Player`, 1..100 concurrent `BatchCollector` conversions, natural-order `pdf-merge`, E4 clean exit.

**Broken / not verified:** Interactive Windows Explorer right-click UI (user manual check below); mixed-extension Explorer menu visibility (`.png` + `.jpg` — `SystemFileAssociations\image` perceived-type fallback not yet added/needed unless desired).

**Manual test checklist (for user's PC):**
1. Copy 20 `.jpg` files (e.g. from `desktop-windows\tests\fixtures\output\img\photo.jpg`) into a test folder. Select all 20 → Right-click → **Show more options** → **Convert with DropShift** → **PNG image**. Expected: 20 `.png` files appear, no console window flashes, and Task Manager shows 0 `DropShift*` processes afterwards.
2. Copy `simple-3pages.pdf` as `doc1.pdf`, `doc2.pdf`, `doc10.pdf`. Select all 3 → Right-click → **Show more options** → **Convert with DropShift** → **Merge selected PDFs**. Expected: 1 merged PDF (`doc1-merged.pdf`) with pages in `doc1` → `doc2` → `doc10` order.
3. Right-click 1 `.png` + 1 `.jpg` together → **Show more options** (confirm whether **Convert with DropShift** is hidden on mixed extensions as expected with per-extension `SystemFileAssociations`).

**Proposals (out of scope):** Add `SystemFileAssociations\image` perceived-type registration if mixed-extension image selection (`.png` + `.jpg`) is desired in Explorer.

---

# STATUS (after M1 — CLI conversions)

Windows: 10.0.26300 (Windows 11)   .NET SDK: 8.0.428   Date: 2026-12-02

## M1 — CLI conversions and verification

**Handoff vs repo:** Added `tests/DropShift.Core.Tests` (57 xUnit tests), `tests/DropShift.FixtureGen` + `tests/fixtures/generate.ps1` + `tests/fixtures/README.md`, `tests/e2e/run-cli-tests.ps1`, and `docs/CONVERSION_MATRIX.md`.

**Built:**
- `dotnet build DropShift.sln -c Release --no-restore` → Build succeeded. 0 Warning(s) 0 Error(s).
- `dotnet test -c Release --no-build` → Passed! 57/57 tests in `DropShift.Core.Tests`.

**Ran:**
- `powershell -ExecutionPolicy Bypass -File tests\e2e\run-cli-tests.ps1` → Total: 37, Failed: 0 (all 37 passed; missing-engine routes for ffmpeg/Ghostscript/LibreOffice showed the winget Yes/No prompt and declined cleanly).
- `tests/e2e/run-cli-tests.ps1` also verified: `DropShift.Cli.exe` exits cleanly with no leftover `DropShift.Cli` processes or `*.part-*` files; conflict policies (`Rename`, `Overwrite`, `Skip`) preserve existing/input files; 20 concurrent single-path CLI launches (`BatchCollector`) produced 20 outputs with 0 drops/duplicates; special filenames (spaces, `&`, `()`, `[]`, `'`, Arabic, 120-char stem) and same-basename files in different folders succeeded.

**Fixes applied in M1:**
1. `PdfExporter.AutoDir`: avoided double-adding `dir="auto"` if an element already has `dir=`.
2. `UserPreferences.HiddenTargets`: defaulted to the 8 unverified targets (`mp3`, `wav`, `flac`, `mp4-compressed`, `gif`, `pdf-compress`, `pdf-pages-png`, `pdf-pages-jpg`) until their engines are installed and verified in M4.
3. `ContextMenuRegistrar`: also skips presets whose `TargetFormat` is in `HiddenTargets`.
4. `tests/e2e/run-cli-tests.ps1`: checked `IsWindowVisible` in `FindDialog` and sent `WM_CLOSE` alongside `IDOK` so OK-only failure dialogs dismiss reliably in headless test runs.

**Works:**
- Images (`png`, `jpg`, `webp`, `ico`, EXIF upright, images → A4 `pdf`), `md`/`txt`/`html`/`docx` → `pdf` (via Edge headless / Mammoth), `docx` → `md`/`html`, `pdf-merge` (including real Edge-printed PDF), `pdf-split`, `pdf-rotate`, `pdf-extract`.

**Broken / not verified (deferred to M4 — engines not installed on this PC):**
- `mp3`, `wav`, `flac`, `mp4-compressed`, `gif`, >1-minute ffmpeg job + Cancel (needs `ffmpeg`).
- `pdf-compress` smaller-output check, `pdf-pages-png`, `pdf-pages-jpg` (needs `Ghostscript`).
- `ppt`/`pptx`/`xls`/`xlsx`/`doc`/`rtf`/`odt` → `pdf` (needs `LibreOffice` or `MS Office`).
- Real Explorer menu placement & multi-select (`E1`, `E2`) → M2/M3.

**Decisions changed:** None.

**Proposals (out of scope):** Chrome extension "Download as…" via Native Messaging (parked for after M7).

---

## M0 — Green build

**Handoff vs repo:** All files listed in handoff §4 exist and match their described status
(Directory.Build.props, DropShift.sln, Core/Cli/App sources, windows/install.ps1, windows/uninstall.ps1).
tests/, docs/CONVERSION_MATRIX.md and STATUS.md did not exist yet, exactly as §4 says (created in M1 / per milestone).
No v1 leftovers: no .reg files, no NativeMessagingHost.cs, no com.dropshift.host.json, no Chrome extension, no WebView2
(the only 'legacy' strings left are the intentional cleanup keys in ContextMenuRegistrar.Remove).
Known deltas: #1 fixed in this milestone; #2–#7 still present as designed (each belongs to its milestone, M2/M3/M4/M7).

**Built:**
- 'git init' → baseline commit 4d4cfb5 ('Baseline: untouched starter kit (handoff v3)') of the untouched kit.
- 'dotnet restore desktop-windows/DropShift.sln' → OK (restore initially reported NU1902 for Mammoth 1.8.0, see Decisions changed).
- 'dotnet build desktop-windows/DropShift.sln -c Release' → Build succeeded. 0 Warning(s) 0 Error(s).
  Core, Cli and App all compile on Windows for the first time (handoff said 'never built on Windows' — confirmed: 1 real compile error, fixed below).

**Ran (read-only probes, no registry writes, no installs):**
- 'dotnet --info' → SDK 8.0.428, runtimes: NETCore.App 8.0.34/9.0.23/10.0.15, WindowsDesktop.App 8.0.34/9.0.23/10.0.15, win-x64.
- Engine probe: ffmpeg NOT on PATH · Ghostscript NOT found · LibreOffice NOT found · MS Office COM not registered ·
  Edge found at C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe · winget present.
  → M1 will verify the in-process routes (SkiaSharp, PdfSharpCore) and Edge routes; media / Ghostscript routes need M4 installs.

**Fixes applied:**
1. SettingsWindow.axaml: Avalonia 11.1.3 has no Grid.ColumnSpacing (AVLN2000) → removed the attribute, added Margin='8,0,0,0' to the Browse button.
2. Known delta 1: UserPreferences.MultiSelectModel default 'Document' → 'Player' (kept set on parent and child verbs in ContextMenuRegistrar).
3. SkiaSharp stays 2.88.8 — verified equal to what Avalonia.Skia 11.1.3 pulls in (project.assets.json).

**Decisions changed:**
- Mammoth 1.8.0 → 1.13.0. Restore complained (NU1902, moderate, GHSA-rmjr-87wv-gf87) and handoff allows bumping
  'if restore complains'; rebuild is green and the API used (DocumentConverter.ConvertToHtml) still compiles.
- No architecture changes; no library added or removed.

**Works:** Release build of all three projects; WinExe Cli stays Avalonia-free (WinForms only for progress/dialogs).

**Broken / not verified:** Runtime conversions not yet exercised (M1). E1–E7 not yet run.

**Proposals (out of scope):** —
