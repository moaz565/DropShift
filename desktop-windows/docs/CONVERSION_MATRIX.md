# DropShift conversion matrix

Status: after M4 (2026-12-02). Verified = actually run on this Windows PC and the output was checked.

## Engines detected on this PC

| Engine | Where | Status |
|---|---|---|
| SkiaSharp 2.88.8 | in-process | installed, aligned with Avalonia.Skia |
| PdfSharpCore 1.3.65 | in-process | installed |
| Mammoth 1.13.0 / Markdig / ReverseMarkdown | in-process | installed |
| Edge headless | C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe | installed |
| FFmpeg (Gyan.FFmpeg 9.1) | WinGet Packages / Links | installed |
| mutool (ArtifexSoftware.mutool 1.28.5) | WinGet Packages / Links | installed |
| Ghostscript (detect-only) | — | **not installed** (detect-only, optional for pdf-compress) |
| LibreOffice (TheDocumentFoundation.LibreOffice 26.8.3.1) | C:\Program Files\LibreOffice\program\soffice.exe | installed |
| Microsoft Office COM | — | not registered on this PC |

## Target routes

| Target | Input | Engine | Verified | Notes / limitations |
|---|---|---|---|---|
| png | png/jpg/webp/ico/… | SkiaSharp | **yes** | EXIF orientation applied; transparency kept |
| jpg | png/jpg/webp/ico/… | SkiaSharp | **yes** | alpha flattened on white; EXIF applied; quality option |
| webp | png/jpg/webp/ico/… | SkiaSharp | **yes** | quality option |
| ico | png/jpg/webp/ico/… | SkiaSharp | **yes** | multi-size 256..16, PNG payloads |
| pdf | png/jpg/webp/… (images) | PdfSharpCore | **yes** | one image per A4 page (landscape if wide); N images in one invocation = ONE pdf |
| pdf | md / html / txt | Edge headless | **yes** | fresh --user-data-dir, --no-pdf-header-footer; Arabic gets dir=auto |
| pdf | docx | Office COM → LibreOffice → Mammoth + Edge headless | **yes** | LibreOffice 26.8.3.1 verified on this PC; tables + images preserved; fallback chain works |
| pdf | doc/rtf/odt/ppt/pptx/xls/xlsx | Office COM → LibreOffice | **yes** | verified with LibreOffice 26.8.3.1 (`presentation.pptx`, `spreadsheet.xlsx` → PDF) |
| pdf-compress | pdf | Ghostscript (detect-only) | **UNVERIFIED** | not in `HiddenTargets`; shown only when Ghostscript is detected. Menu is built at `--install-menu` time, so re-run it after installing Ghostscript |
| pdf-pages-png / pdf-pages-jpg | pdf | mutool (PNG); mutool PNG + SkiaSharp for JPG | **yes** | verified with mutool 1.28.5 on 1-page and 3-page PDFs (mutool has no JPG raster format, so JPG uses PNG→SkiaSharp) |
| pdf-merge | pdf (2+) | PdfSharpCore | **yes** | reads PdfSharpCore AND a real Edge-printed PDF; natural filename order; all-or-nothing |
| pdf-split | pdf | PdfSharpCore | **yes** | one PDF per page in a zip |
| pdf-rotate | pdf | PdfSharpCore | **yes** | 90° steps |
| pdf-extract | pdf | PdfSharpCore | **yes** | page range via options window; CLI default = all pages |
| pdf-watermark | pdf | PdfSharpCore | **yes** | engine test with real text; needs font resolver (set); CLI without text fails with a clear message |
| pdf-text | pdf | mutool (draw -F text) | **yes** | verified with mutool 1.28.5 on 1-page, 3-page, Arabic, and scanned PDFs; UTF-8 BOM output; scanned PDFs fail with clear message |
| mp3 / wav / flac | video/audio | ffmpeg | **yes** | verified with FFmpeg 9.1 (`sample70.mp4` → mp3, `sample.mp3` → wav, `sample.wav` → flac) |
| mp4-compressed | video | ffmpeg | **yes** | verified with FFmpeg 9.1 (`sample70.mp4` → `sample70-compressed.mp4`); E7 progress + Cancel verified |
| gif (animated) | video | ffmpeg | **yes** | verified with FFmpeg 9.1 (`sample70.mp4` → `sample70.gif`); GIF as INPUT image untested |
| docx-md | docx | Mammoth + ReverseMarkdown | **yes** | tables and images survive |
| docx-html | docx | Mammoth | **yes** | Arabic text preserved |

## Cross-cutting behaviour (verified in M1)

- **Inputs are never modified** (hash-checked before/after every run).
- **Conflict policies:** Rename → `name (1).ext`; Overwrite → replaces; Skip → leaves the existing file. Same-extension
  conversions always rename away from the input (input can never be the output).
- **Temp file → move:** output is written as `name.part-<guid>.<ext>` then moved; no partial final files;
  no `*.part-*` files were left behind in any test.
- **Batch collector:** 20 CLI processes each started with one file (Explorer behaviour) → one leader collected all 20,
  converted each exactly once, zero dropped, zero duplicated, all exit 0.
- **Natural order:** multi-file results are named after the first file in Explorer natural order
  (e.g. `printed-from-browser.pdf` sorts before `simple-3pages.pdf`).
- **Missing engine:** a Yes/No winget dialog is shown and declined = clean exit, input untouched (ffmpeg, Ghostscript,
  LibreOffice routes all exercised).
- **Encrypted PDF:** clear failure (`A password is required to open the PDF document.`), dialog + log path shown,
  input untouched.
- **Nothing left running:** no DropShift.Cli processes and no `.part-*` files after every single test case.

## Not yet verified

- >1 minute ffmpeg job + Cancel from the progress window (needs ffmpeg → M4).
- pdf-compress actually producing a smaller file (needs Ghostscript → M4).
- Office COM / LibreOffice fidelity (E5) and start-up latency (E3) → M6.
- E2 menu placement and real Explorer multi-select (E1) → M2/M3.
- pdf-merge on PDFs with compressed object streams from other producers (worked on an Edge PDF; more real-world PDFs in M4/M6).
