# DropShift — Agent Rules (Always On)

Read `ANTIGRAVITY_HANDOFF.md` (v3, the single source of truth) completely before editing code. Follow its architecture, decisions and the `§11` `STATUS.md` template unless real Windows testing proves a decision wrong. If `HANDOFF_PATCHES.md` or `ANTIGRAVITY_PROMPT.md` exist, they are obsolete: ignore them and tell the user to delete them. Never create a `GEMINI.md` (it would override this file).

## Product Contract & Scope
- **Personal Windows-only tool:** one user, one PC. No code signing, hardening, installer packaging or distribution work.
- **Zero background presence:** never add a Windows service, tray icon, startup `Run` key, scheduled task, file watcher or resident process. About 3 seconds after a CLI job, **nothing DropShift started** may remain: no `DropShift*` process, no engine child process DropShift launched, no named pipe, `*.part-*` file or `dropshift-*` temp folder. Verify by **process ownership (PIDs and child trees), never by executable name**: the user may have Edge, Word or LibreOffice open. Never require those to be absent and never kill a process DropShift did not start.
- **Projects (`net8.0-windows`):** `DropShift.Core` = pure C# logic, **no UI dependencies**. `DropShift.Cli` (`WinExe`) = fast right-click entry point, **never** references Avalonia, WinForms only for the delayed progress window and dialogs. `DropShift.App` (Avalonia) = runs only when explicitly opened.
- **Multi-select:** do not assume how many processes Explorer starts. The CLI must handle several paths in one invocation **and** several single-path invocations (`BatchCollector`). Never drop an argument; never process a file twice.
- **Safe writes:** write to `<name>.part-<guid>.<ext>` beside the target, then move. **Never** overwrite or modify an input file. Apply conflict policy per output. A merge is one all-or-nothing job.
- **Winget prompt:** keep the in-app "`<engine>` missing — install with winget? Yes/No" dialog.
- **Honest matrix:** maintain `docs/CONVERSION_MATRIX.md`; keep unverified targets in `HiddenTargets` until verified. Do not copy Filee's code, branding or UI.

## Parked / Out of Scope (do NOT build)
Chrome/browser extension or Native Messaging · "Open with…" / `OpenWithProgids` registration (legacy keys are only removed) · Windows 11 top-level `IExplorerCommand`/sparse MSIX · PDF Studio, annotation, signing, PDF text editing · watch folders, auto-update, code signing, bundled/pruned LibreOffice. Write useful ideas under `Proposals (out of scope)` in `STATUS.md` instead.

## Grounding & Verification
- **Inspect first:** `git status --short` and `dotnet --info`; compare handoff §4 with the files on disk and report discrepancies.
- **Never claim untested success.** A milestone, route or experiment passes only if you ran it on Windows and verified the output opens/plays. If a check needs the user's PC, stop there and give exact steps.
- **No invented IDs, flags, URLs or APIs.** Verify with `winget show`, package docs or the compiler. `PDFsharp` 6.5.0+ is AGPL/commercial (6.2.4 is the last MIT release); do not introduce it or replace PdfSharpCore without approval.
- **Milestone gate:** strictly `M0` → `M7`, one prompt at a time. Keep fixing within a milestone; stop only when blocked on the user or at an approval gate.
- **`STATUS.md`:** update after every milestone; newest first, keep earlier sections.
- **Commits:** commit a milestone only after the user approves it (the next prompt says so). Never amend, never push, never include unrelated changes. Only exception: a baseline commit of the untouched kit if the repo has no commits.
- **M0–M1:** no `reg add` / `reg delete` / `reg import`, no `winget install`, no `install.ps1`. Read-only `reg query`, `winget show`, `winget search` are fine.

## Approval Gates
1. **Before M2 (registry):** run `--install-menu --dry-run`, show the exact `HKCU` keys/values, and wait for the user to reply exactly "approved".
2. **Before any engine install on the dev PC:** show the exact winget package IDs and commands and get approval.
3. **Before adding any library or engine** the kit does not already use: show the failing-test evidence and get approval.
