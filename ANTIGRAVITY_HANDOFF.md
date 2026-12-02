# DropShift — Windows build handoff (v3)

Personal file-converter for **one user, one PC**. No signing, no hardening, no distribution concerns.
What matters: it works, it is fast, and it leaves **nothing of DropShift running** after a right-click conversion.

> **Status: scaffold, never built on Windows.** The code was compile-checked only on Linux against stub packages
> (SkiaSharp / PdfSharpCore / Mammoth / Markdig / ReverseMarkdown) and a WinForms stub; the Avalonia project was not compiled at all.
> Expect real compile errors and API mismatches. **M0 is a green build.**
>
> **v3 note:** this file is the single source of truth. The earlier `HANDOFF_PATCHES.md` is folded in and obsolete (delete it if present).
> Where the starter code still differs from this spec, see the table in §4 ("Known deltas").

---

## 1. Priorities and scope

| Pri | What |
|-----|------|
| **P0** | **Right-click conversions in Explorer with no DropShift app/service/tray running in the background.** Explorer launches a tiny exe, it converts, it exits. |
| P1 | Settings + "Convert with options…" in an Avalonia app that only runs **when the user opens it**. |
| P2 | Missing engines (ffmpeg, mutool, LibreOffice) are detected and offered via `winget install`, with the user's approval. Ghostscript is detect-only (optional, for `pdf-compress`) and is never installed by DropShift. |
| **Later — do NOT start** | Chrome extension / Native Messaging · "Open with…" / `OpenWithProgids` registration · Windows 11 top-level menu (`IExplorerCommand`) · PDF Studio window · auto-update · code signing · bundled/pruned LibreOffice. |

### Product-scope clarification
The current release is the Windows Explorer right-click converter and its on-demand settings/options app. "PDF editing" means only the
structural operations explicitly implemented and tested (merge, extract, split, rotate, watermark); it does **not** include editing existing
PDF text or an annotation/signing editor. A browser "Download as…" feature is a planned later phase, not part of M0–M7; it would be a browser
extension context-menu item on a download link in a page (extensions cannot add items to Chrome's built-in Downloads menu). Do not begin it
without explicit approval.

**Don't advertise untested routes.** Maintain `docs/CONVERSION_MATRIX.md` (source → target, engine actually used, prerequisites, fallbacks,
limitations, verified yes/no). Until M1 verifies a target, hide it from the menu (`HiddenTargets` in `settings.json`; disable presets that use it);
unhide it once verified.

## 2. The P0 contract (non-negotiable)

1. Right-click → **Convert with DropShift** → pick a target → `DropShift.Cli.exe` starts, converts, **exits**.
2. **Nothing DropShift started is still running** ~3 s after the job: no `DropShift*` process, no engine child process that DropShift launched
   (ffmpeg, Ghostscript, soffice, a headless browser, an installer), no named pipe/mutex, no `*.part-*` files, no `dropshift-*` temp folders.
   Verify by **process ownership** (the PIDs DropShift started and their child tree), **never by executable name alone**: the user may have Edge,
   Word, PowerPoint or LibreOffice open, and those must neither be required to be absent nor ever be killed.
3. No Windows service, Run key / startup entry, scheduled task, tray icon or file watcher. Ever.
4. `DropShift.Cli` must **not** reference Avalonia. It is a `WinExe` (no console flash) using WinForms only for a small progress window and message/prompt boxes.
5. Quick jobs (< `ShowProgressAfterMs`, default 600 ms) show **no window**. Slow jobs show a small progress window with Cancel. Failures always show a message box with the log path. Success is silent.
6. Works for 1 file and for many files selected at once (§5, "Multi-select").
7. `DropShift.App.exe` (Avalonia) is launched only explicitly: by "Convert with options…" or by the user opening settings.

## 3. Architecture

```
Explorer right-click (HKCU\Software\Classes\SystemFileAssociations\.ext\shell\DropShift\shell\*)
        │  one process per selected file is EXPECTED for command-line verbs, but verify in E1; one process with several paths is also handled
        ├─► DropShift.Cli.exe --to <target> "<file>"        (WinExe, WinForms only for progress/errors)
        │       BatchCollector: first process = leader, others pipe their paths to it and exit
        │       ConversionEngine (Core) → ffmpeg / Ghostscript / Skia / PdfSharpCore / Office COM / LibreOffice / Edge headless
        │       exits
        └─► DropShift.App.exe --options "<file>"            (Avalonia; same batch trick; closes when the user is done)

Settings:  %APPDATA%\DropShift\settings.json   (written by App, read by Cli at every start; no IPC)
Logs:      %LOCALAPPDATA%\DropShift\logs\dropshift-YYYYMMDD.log
Install:   %LOCALAPPDATA%\DropShift\  (Cli + App published side by side)
```

## 4. Repo layout, file status, and known deltas

All paths under `desktop-windows/`.

| Path | Status |
|------|--------|
| `Directory.Build.props`, `DropShift.sln` | written; `net8.0-windows`, nullable + implicit usings |
| `src/DropShift.Core/Models/ConversionModels.cs` | written. Options, presets (`PresetOverrides`), `UserPreferences`, results, progress |
| `…/Services/SettingsStore.cs`, `AppPaths.cs`, `Log.cs` | written. Atomic `settings.json`; file logger |
| `…/Services/ProcessRunner.cs` | written. Drains stdout+stderr concurrently, `ArgumentList`, kills the tree of the process it started on cancel |
| `…/Services/FormatRouter.cs` | written. Extension→category map, targets with `Suffix`/`OnlyExtensions`/`OptionsOnly`, output path rules |
| `…/Services/EngineManager.cs` | written. Detect ffmpeg/Ghostscript/LibreOffice/Edge/Office; `InstallViaWingetAsync`; `EngineMissingException` |
| `…/Services/ConversionEngine.cs` | written. Loops over files; `*.part-<guid>.<ext>` then move; ffmpeg progress; Ghostscript |
| `…/Services/ImageTools.cs` | written. EXIF-correct decode, JPG on white, ICO writer, images→A4 PDF |
| `…/Services/PdfTools.cs` | written. merge / extract / split / rotate / watermark (PdfSharpCore) |
| `…/Services/PdfExporter.cs` | written. Office COM → LibreOffice → headless Edge/Chrome (Mammoth, Markdig) |
| `…/Shell/BatchCollector.cs` | written. Named-pipe leader election; `NaturalComparer` |
| `…/Shell/ContextMenuRegistrar.cs` | written. Per-extension HKCU menu from `FormatRouter` + presets; removes legacy keys; Win11 classic-menu toggle |
| `src/DropShift.Cli/Program.cs`, `ProgressForm.cs` | written. The right-click entry point |
| `src/DropShift.App/*` | written. Entry point, `OptionsWindow`, `SettingsWindow` (functional but plain) |
| `windows/install.ps1`, `uninstall.ps1` | written. Build, publish both exes to `%LOCALAPPDATA%\DropShift`, register / unregister menu |
| `tests/`, `docs/CONVERSION_MATRIX.md`, `STATUS.md` | **do not exist yet**; created in M1 / per milestone |

Removed from v1: all `.reg` files (replaced by the registrar), `NativeMessagingHost.cs`, `com.dropshift.host.json`, the Chrome extension, WebView2.

### Known deltas (code → this spec); fix in the milestone shown
| # | The starter code does… | The spec requires… | Milestone |
|---|---|---|---|
| 1 | `UserPreferences.MultiSelectModel` defaults to `"Document"` | default **`"Player"`** (§5) | M0 |
| 2 | no registry dry-run | `DropShift.Cli.exe --install-menu --dry-run` (prints keys, writes nothing) | start of M2 |
| 3 | `InstallViaWingetAsync` had no timeout or per-engine notes | timeout + tree-kill on timeout; Ghostscript is detect-only (never installed via winget) (§5) | M4 |
| 4 | `EngineManager` only reads the process `PATH` | also re-read User+Machine `PATH` from the registry after a winget install | M4 |
| 5 | failure dialog lists up to 5 errors without counts | "N of M failed" + first errors + log path (§5, Batch behaviour) | M4 |
| 6 | `Cli` always runs `BatchCollector` | optionally skip the pipe when one invocation already carries several paths, **only if E1 shows that happens** | M3 |
| 7 | `uninstall.ps1` has `-RemoveFiles` / `-RemoveSettings` | default = complete removal, `-KeepData` keeps settings and logs (§5, "Uninstall") | M7 |

## 5. Decisions already made (change only with evidence, recorded in STATUS.md)

**Menu.** Generated in C#, not a static `.reg`: one cascading `Convert with DropShift` verb per file extension (`SubCommands=""` with nested `shell` keys),
so `.pdf` shows PDF actions and unknown types show nothing. Absolute exe paths; no reliance on `%LOCALAPPDATA%` expanding in `REG_SZ`.
The user approves the exact keys from `--install-menu --dry-run` before anything is written.

**Multi-select.**
- Set `MultiSelectModel=Player` on the parent `DropShift` verb **and on every child verb** (Microsoft says to specify it for all verbs). Legacy registry verbs
  disappear above 15 selected items with `Document` and above 100 with `Player`; 100 is therefore the maximum for this design.
- **Do not assume how many processes Explorer starts.** For command-line verbs it is *expected* (third-party launchers rely on it) that one process per file
  is started even under `Player`, but Microsoft's page does not say so, and COM-based verbs behave differently. E1 measures it.
- The CLI must handle **both**: several paths in one invocation (process them directly) and several single-path invocations (`BatchCollector`).
  Never silently discard an argument and never process the same file twice (de-duplicate by full path, case-insensitive).
- `BatchCollector`: the first process creates a named-pipe server (max 1 instance) and leads; the others retry-connect in a short loop and push their path;
  the leader stops after `BatchWindowMs` (default 400 ms) of silence, then sorts paths in Explorer natural order. Stress-test 20 and 50 near-simultaneous launches.
- Test mixed-extension selections (`.png` + `.jpg`). If the menu disappears for mixed selections, record it and test perceived-type keys
  (e.g. `SystemFileAssociations\image`) as an experiment; do not assume they work.
- If `"%1"` delivers only one file under `Player`, try other argument forms (e.g. `%*`) and record what works.

**Batch behaviour.** Independent conversions continue after a failure. At the end report successes, failures and skips; a failure dialog shows
"N of M failed", the first few errors and the log path. Never silently skip a failed file. A **merge is one job**: all-or-nothing, never a partial merged file.

**File-conflict safety.** Never overwrite an input. Apply the conflict policy (Rename / Overwrite / Skip) independently to each output. If an output cannot be
committed safely, leave the existing destination untouched and report it. Never leave a partially written final file.

**Temp file → move.** Output goes to `name.part-<guid>.ext` beside the target and is moved on success.

**Engines.** No bundling or hand-written downloads. Detect → ask once (the in-app Yes/No dialog is a deliberate feature) → `winget install --id … -e`.
- IDs to verify with `winget show` before relying on them: `Gyan.FFmpeg`, `TheDocumentFoundation.LibreOffice`, `ArtifexSoftware.mutool`.
- **Ghostscript** is detect-only, never installed via winget. Probe in this order: `gswin64c.exe` on PATH, `%ProgramFiles%\\gs\\gs*\\bin\\gswin64c.exe` (pick the newest version), and the Artifex registry key under `HKLM\\SOFTWARE\\Artifex\\GPL Ghostscript`. Do not cache a negative result across runs.
- **mutool** (`ArtifexSoftware.mutool`) is the engine for `pdf-pages-png` and `pdf-pages-jpg`. Install via winget with silent install (portable zip). Use `mutool draw -r DPI -o <outdir>\\page-%d.png <input.pdf>`. For JPG, render PNG first then convert via SkiaSharp if mutool cannot write JPG directly.
- **pdf-compress** keeps Ghostscript as the engine, but is a DETECT-ONLY optional engine. DropShift never tries to install it. The route stays in HiddenTargets unless Ghostscript is found on this PC. If the user triggers it without Ghostscript, show: "Install Ghostscript from ghostscript.com to enable PDF compression." Never offer a winget install for it.
- **After a winget install** re-read the User and Machine `PATH` from the registry (`HKCU\Environment`, `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment`)
  in addition to probing the WinGet `Links` / `Packages` folders, so the waiting job finds the binary without restarting.

**PDF libraries.** `PdfSharpCore` stays the default. `PDFsharp` 6.5.0+ is AGPL/commercial and fails at runtime unless a licence is loaded; NuGet goes from 6.2.4 (last MIT)
straight to 6.5.0. Do not introduce 6.5.0+ without reviewing the licensing; if evaluating 6.2.4, test its real PDF reading/writing and .NET compatibility. Do not
automatically replace PdfSharpCore: report licensing, compatibility and trade-offs first. `QPDF.QPDF` (Apache-2.0) is a candidate for merge/split/extract/rotate if
PdfSharpCore fails on real PDFs; it does not downsample images, so it cannot replace Ghostscript for compression. **Nothing is added without the user's approval.**

**Office / Markdown / HTML → PDF.** Order: Microsoft Office COM → LibreOffice → headless Edge/Chrome (Mammoth for docx, Markdig for md). docx via Mammoth→HTML→Edge is a
*basic-layout* fallback; `.pptx/.xlsx` need Office or LibreOffice. Never quit an Office instance that was already running.

**Headless browser flags.** `--headless=new` (or plain `--headless`) with `--no-pdf-header-footer`, `--print-to-pdf=…`, and a **fresh temp `--user-data-dir` deleted in `finally`**.
Never `--headless=old` (removed in Chrome 132; Edge-specific behaviour is unverified, so confirm on the installed version). Test while a normal Edge window is open.

**Arabic/RTL.** HTML handed to the browser gets `dir="auto"` on block elements. Keep that.

**Publish** framework-dependent (needs the .NET 8 runtime, including the Desktop runtime for the WinForms CLI); `-SelfContained` is a switch. State this requirement in the README.

**Uninstall.** Default (user decision, 2026-12-02): COMPLETE removal of everything DropShift created: its registry entries (including the legacy keys), the installed binaries, caches, logs and `settings.json`. Never touch unrelated files.
`-KeepData`: keep `settings.json` and the `logs` folder. Engines installed through winget (ffmpeg, mutool, LibreOffice) and a manual Ghostscript are separate programs and are NOT removed; the script prints the `winget uninstall` commands. The Windows 11 classic-menu tweak is reverted only with `-ClassicMenuOff`.

## 6. Milestones (one prompt each; stop and wait for the user's approval at the end of each)

Sequence for every milestone: complete → run the acceptance checks → update `STATUS.md` → show the changes and results → **wait for approval** → commit (as the first step of the next prompt).

| Prompt | Milestone | Content and acceptance |
|---|---|---|
| 0 | **M0 Green build** | Verify OS and SDK; compare §4 with the disk; `dotnet restore` + `dotnet build -c Release` on Windows; fix real errors (keep SkiaSharp aligned with Avalonia.Skia); apply delta 1. No registry writes, no installs. |
| 1 | **M1 CLI conversions** | Generated fixtures (§8) + xUnit tests for pure logic; every target via `DropShift.Cli.exe --to <id> <fixture>` with engines already installed; outputs open/play, inputs untouched, conflict policies safe; a >1-minute ffmpeg job finishes and can be cancelled from the progress window's Cancel button; `pdf-compress` verified smaller (or reported as unable); `docs/CONVERSION_MATRIX.md`; unverified targets stay hidden. |
| 2 | **M2 Right-click menu + M3 Multi-select** | `--install-menu --dry-run` (delta 2) → user says "approved" → `install.ps1` → verify §2; E1 (multi-select), E2 (placement), E4 (nothing left behind). Acceptance: 20 images → "PNG" converts all 20 once; 3 PDFs → "Merge" gives **one** PDF in natural order; no dropped or duplicated files. |
| 3 | **M4 Errors, progress, cancel, winget** | Deltas 3–5; E7 (ffmpeg progress). Missing engine → prompt → approved winget install → same job continues. Cancel stops only DropShift-owned processes and removes `*.part-*`; every failure logs and shows the dialog (read-only folder, encrypted PDF, locked file). |
| 4 | **M5 Settings app** | `SettingsWindow` saves, re-registers the menu (respecting `HiddenTargets` and presets), toggles classic menu, shows engine status; changes apply on the next right-click. `OptionsWindow` shows only relevant controls and opens **one** window for a multi-file selection. |
| 5 | **M6 Fidelity + M7 Cleanup** | E3 (start-up latency), E5 (Office COM), E6 (headless Edge); tune Image→PDF, ffmpeg presets, GIF size; unhide verified routes; uninstall in both modes (delta 7); README. |
| 6 | **Final commit** | Commit the approved M6/M7 work. |

### Experiment → milestone
E1 → M3 · E2 → M2 · E4 → checked at M2, M3, M4 and M7 · E7 → M4 · E3, E5, E6 → M6.

## 7. Experiments (record results in STATUS.md)

- **E1 Multi-select.** With `Player` (default) select 1, 2, 15, 20, 50 and 100 same-extension files, mixed extensions, and 3 PDFs → Merge. Also compare `Document`
  at 15 vs 16 files. For each click log: raw arguments, number of processes started, start timestamps. Decide from evidence: keep `BatchCollector` always, or skip it when one
  invocation already has several paths. Tune `BatchWindowMs` and the pipe retry loop. Result must be zero dropped and zero duplicated files.
- **E2 Menu placement.** Do the HKCU `SystemFileAssociations` verbs show and cascade on Windows 10 and on Windows 11 under "Show more options"? Does the classic-menu toggle bring them to the first level after an Explorer restart?
- **E3 Start-up latency.** Time from process start to the first conversion step: framework-dependent vs ReadyToRun vs `-SelfContained`. Goal: feels instant.
- **E4 Nothing left behind (by ownership).** After jobs finish: every process DropShift started (and its children) has exited; no leftover pipe, `*.part-*` or `dropshift-*` temp folder. Do **not** require unrelated processes (Edge, Word, soffice…) to be absent, and never kill them.
- **E5 Office COM.** Mark-of-the-Web (downloaded) files → Protected View? Word/PowerPoint already open? The user's open instance must never be quit.
- **E6 Headless Edge.** Flags valid on the installed Edge, with a fresh `--user-data-dir`, while a normal Edge window is open; Arabic + English mixed text, tables, images.
- **E7 ffmpeg progress.** Does `time=` parsing update the bar? If stderr buffering lags, switch to `-progress pipe:1`.

## 8. Test matrix and fixtures

**Fixtures are generated, small and reproducible.** Commit a generator (`tests/fixtures/generate.ps1` or a test-project helper) and `tests/fixtures/README.md` listing each fixture's expected properties
(EXIF orientation, transparency, Arabic text, tables, media duration). Prefer tiny deterministic files; do not commit large binaries (a ~70 s test video from ffmpeg's `testsrc` is enough).
If the generator needs a tool that is not installed, ask; do not install it. A fixture existing proves nothing about a route.

Needed: mp4 (>60 s), mp3, wav; JPG with EXIF rotation, PNG with transparency, WebP, GIF; 3 PDFs (Word export, large/scanned-like, browser "Print to PDF") and one encrypted PDF (expected: clear failure message);
docx with table + image, docx with Arabic text, pptx, xlsx, md with table, html with image, txt.
Filenames: spaces, `&`, `()`, `[]`, `'`, non-ASCII (Arabic), very long paths, a file under OneDrive Desktop, a read-only folder (clear error), a file open in another app.
xUnit project `tests/DropShift.Core.Tests` for pure logic: `ParsePageRange`, `ResolveOutputPath` conflict rules, `FormatRouter.GetValidTargets`, `PresetCatalog.Apply`, `NaturalComparer`, `PdfExporter.AutoDir`. Keep Core UI-free so it stays testable.

## 9. Rules for you (Antigravity)

1. **Never say something works unless you ran it.** State exactly what you executed and what you observed.
2. **`STATUS.md`:** update after every milestone using §11. Keep history: newest milestone first, previous sections preserved below. If something fails, say so with the log excerpt.
3. **Commits:** commit a milestone only **after the user approves it** (the next prompt tells you to). Never amend, never push, never include unrelated changes. The only commit allowed before approval is a baseline commit of the untouched kit if the repo has none.
4. **M0–M1 forbid mutating commands:** no `reg add` / `reg delete` / `reg import`, no `winget install`, no `install.ps1`. Read-only `reg query`, `winget show` and `winget search` are allowed.
5. **Approvals.** Ask once, before M2, for the registry (show the dry-run listing, wait for the word "approved"). Ask before any engine install on the dev PC (exact package IDs and commands). Ask before adding any new library or engine (with evidence from a failing test). The in-app Yes/No winget dialog is a runtime feature, not one of your approvals.
6. **Do not invent** download URLs, package IDs, hashes, flags or API names; verify with `winget show`, package docs, or the compiler.
7. **Do not add a background process of any kind,** and do not add Avalonia (or anything heavy) to `DropShift.Cli`. Keep `DropShift.Core` UI-free. Keep the temp-file/move logic and "never overwrite the input".
8. Don't expand scope into the "Later" list; write ideas under "Proposals" in `STATUS.md`.
9. If a decision in §5 is wrong on real Windows, change it and record why, with evidence.
10. Keep fixing within a milestone; stop only when blocked on something that needs the user. A failing check is not a reason to stop early; an unrun check is not a pass.

## 10. Known risks I could not verify (check early)

- `PdfSharpCore` is a community port of old PDFsharp 1.x and may fail to **open some PDFs** (notably compressed object streams). Report failing files and ask before changing libraries (§5).
- Watermark text needs a font resolver in PdfSharpCore (`GlobalFontSettings.FontResolver`); the call in `PdfTools.Watermark` is a best guess.
- `winget` IDs and silent-install flags are unverified except that Ghostscript silent install is known to be disabled from 10.01.0.
- How Explorer passes multiple files under `Player` for command-line verbs is unverified (E1). `ExtendedSubCommandsKey` is not used; if a cascade does not render, check that first.
- The Avalonia XAML named-control generation and `StartWithClassicDesktopLifetime` setup were never compiled.
- Self-contained size and start-up were not measured.

## 11. STATUS.md template (newest milestone on top; keep earlier sections)

```
# STATUS (after Mx)
Windows: <version/build>   .NET SDK: <ver>   Date: <date>
Handoff vs repo: <files/features the handoff claims that do not exist or differ>
Built: <command> → <result>
Ran: <exact commands / what you clicked>
Works: …
Broken / not verified: …
Experiments: E1 <result>, E2 <result> …
Decisions changed: <what, why, evidence>
Proposals (out of scope): …
```

## 12. Later (parked, do not build now)

Chrome extension "Download as…" via Native Messaging (on-demand host that always replies with JSON and never deletes files itself) · "Open with…" / `OpenWithProgids` registration
(unverified for Chrome downloads; legacy `DropShift.Assoc` keys are only removed) · Windows 11 top-level menu via a native `IExplorerCommand` + sparse package · PDF Studio window ·
bundled/pruned LibreOffice · auto-update · signing.
