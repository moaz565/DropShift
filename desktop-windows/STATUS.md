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
