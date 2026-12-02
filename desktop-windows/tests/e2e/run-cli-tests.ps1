<#
  End-to-end CLI tests for DropShift.Cli.exe (M1).
  Runs every FormatRouter target against the generated fixtures using ONLY engines already
  installed on this PC; expected missing-engine cases are declined (dialog auto-closed) and
  recorded as pending-verification. Verifies outputs, input immutability, conflict policies,
  batch collection, and that nothing DropShift started is left running.

  Usage:  powershell -ExecutionPolicy Bypass -File tests\e2e\run-cli-tests.ps1 [-Build] [-SkipMissingEngineChecks]
#>
param(
    [switch]$Build,
    [switch]$SkipMissingEngineChecks
)
$ErrorActionPreference = "Stop"

$Repo      = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$Cli       = Join-Path $Repo "src\DropShift.Cli\bin\Release\net8.0-windows\DropShift.Cli.exe"
$Fixtures  = Join-Path $Repo "tests\fixtures\output"
$Work      = Join-Path $PSScriptRoot "out"
$SettingsFile = Join-Path $env:APPDATA "DropShift\settings.json"

if ($Build) {
    Write-Host "Building..." 
    dotnet build (Join-Path $Repo "DropShift.sln") -c Release | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "build failed" }
}
if (-not (Test-Path $Cli)) { throw "Cli exe not built: $Cli" }
if (-not (Test-Path (Join-Path $Fixtures "img\photo.jpg"))) { throw "Fixtures missing - run tests\fixtures\generate.ps1 first" }

if (Test-Path $Work) { Remove-Item -Recurse -Force $Work }
New-Item -ItemType Directory -Force -Path $Work | Out-Null

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class Win32 {
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    public static IntPtr FindDialog(int pid) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == pid && IsWindowVisible(h)) {
                var sb = new StringBuilder(64);
                GetClassName(h, sb, 64);
                if (sb.ToString() == "#32770") { found = h; return false; }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
"@

# ---------------- helpers ----------------

function Default-Settings {
    [ordered]@{
        Defaults = [ordered]@{
            AudioBitrateKbps = 192; VideoCrf = 24; VideoMaxWidth = 1280; ImageQuality = 85
            ImageScalePercent = 100; PdfDpi = 150; PdfCompression = "ebook"; PageRange = ""
            WatermarkText = ""; RotateDegrees = 90; OutputSuffix = ""; ConflictPolicy = "Rename"
        }
        OutputLocation = "SameFolder"; CustomOutputFolder = ""
        Presets = @(
            [ordered]@{ Id = "preset-mp3-320"; Label = "MP3 (320 kbps)"; TargetFormat = "mp3"; Categories = @("Video","Audio"); EnabledInMenu = $true; Overrides = [ordered]@{ AudioBitrateKbps = 320 } },
            [ordered]@{ Id = "preset-video-small"; Label = "Small MP4 (max 1280 px)"; TargetFormat = "mp4-compressed"; Categories = @("Video"); EnabledInMenu = $true; Overrides = [ordered]@{ VideoCrf = 28; VideoMaxWidth = 1280 } },
            [ordered]@{ Id = "preset-pdf-email"; Label = "Compress PDF (email)"; TargetFormat = "pdf-compress"; Categories = @("Pdf"); EnabledInMenu = $true; Overrides = [ordered]@{ PdfCompression = "ebook" } },
            [ordered]@{ Id = "preset-webp-web"; Label = "WebP for web (85%)"; TargetFormat = "webp"; Categories = @("Image"); EnabledInMenu = $true; Overrides = [ordered]@{ ImageQuality = 85 } },
            [ordered]@{ Id = "preset-img-half"; Label = "Resize image 50% (JPG)"; TargetFormat = "jpg"; Categories = @("Image"); EnabledInMenu = $true; Overrides = [ordered]@{ ImageScalePercent = 50; OutputSuffix = "-half" } }
        )
        HiddenTargets = @()
        BatchWindowMs = 400; ShowProgressAfterMs = 600; AutoCloseResultSeconds = 0
        MultiSelectModel = "Player"
        FfmpegPath = ""; GhostscriptPath = ""; LibreOfficePath = ""
    }
}

function Set-Settings([hashtable]$prefs) {
    New-Item -ItemType Directory -Force -Path (Split-Path $SettingsFile) | Out-Null
    Set-Content -Path $SettingsFile -Value ($prefs | ConvertTo-Json -Depth 10) -Encoding UTF8
}

function Invoke-Cli {
    param(
        [string]$ArgString,
        [string]$ExpectDialog = "none",   # none | ok | yesno
        [int]$TimeoutSec = 180
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $Cli -ArgumentList $ArgString -PassThru
    $dialogSeen = $false
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        $p.Refresh()
        if ($p.HasExited) { break }
        $w = [Win32]::FindDialog($p.Id)
        if ($w -ne [IntPtr]::Zero) {
            $dialogSeen = $true
            if ($ExpectDialog -eq "yesno") { [Win32]::PostMessage($w, 0x0111, [IntPtr]7, [IntPtr]::Zero) | Out-Null }
            else {
                [Win32]::PostMessage($w, 0x0111, [IntPtr]1, [IntPtr]::Zero) | Out-Null
                [Win32]::PostMessage($w, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
            }
        }
        Start-Sleep -Milliseconds 250
    }
    $p.Refresh()
    if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() }
    [pscustomobject]@{ ExitCode = $p.ExitCode; DialogSeen = $dialogSeen; ElapsedMs = $sw.ElapsedMilliseconds }
}

function Get-Hash($path) { (Get-FileHash $path -Algorithm SHA256).Hash }

function Copy-Fixture($rel, $destDir, $destName) {
    New-Item -ItemType Directory -Force -Path $destDir | Out-Null
    $src = Join-Path $Fixtures $rel
    $dst = Join-Path $destDir $destName
    Copy-Item $src $dst -Force
    $dst
}

function Assert-Magic($path, [byte[]]$expected, $label) {
    if (-not (Test-Path $path)) { throw "missing output: $path" }
    $b = [IO.File]::ReadAllBytes($path)
    if ($b.Length -lt $expected.Length) { throw "${label}: file too small" }
    for ($i = 0; $i -lt $expected.Length; $i++) { if ($b[$i] -ne $expected[$i]) { throw "${label}: bad magic at byte $i (got $($b[$i]))" } }
}

function Get-JpegSize($path) {
    $fs = [IO.File]::OpenRead($path); $br = New-Object IO.BinaryReader($fs)
    try {
        if ($br.ReadUInt16() -ne 0xD8FF) { throw "not a jpeg" }
        while ($true) {
            $marker = $br.ReadByte()
            if ($marker -ne 0xFF) { continue }
            do { $m = $br.ReadByte() } while ($m -eq 0xFF)
            if ($m -eq 0xD9 -or $m -eq 0xDA) { break }
            $len = [Net.IPAddress]::NetworkToHostOrder($br.ReadInt16())
            if (($m -ge 0xC0 -and $m -le 0xCF) -and $m -notin @(0xC4, 0xC8, 0xCC)) {
                $br.ReadByte() | Out-Null
                $h = [Net.IPAddress]::NetworkToHostOrder($br.ReadInt16())
                $w = [Net.IPAddress]::NetworkToHostOrder($br.ReadInt16())
                return @($w, $h)
            }
            $br.BaseStream.Seek($len - 2, [IO.SeekOrigin]::Current) | Out-Null
        }
    } finally { $br.Close(); $fs.Close() }
    throw "no SOF marker found"
}

function Get-PdfPageCount($path) {
    $text = [IO.File]::ReadAllText($path, [Text.Encoding]::GetEncoding(28591))
    ([regex]::Matches($text, '/Type\s*/Page[^s]')).Count
}

function Check-Cleanup($case) {
    $procs = @()
    for ($grace = 0; $grace -lt 50; $grace++) {   # give exiting processes up to 5 s
        $procs = @(Get-Process -Name "DropShift.Cli" -ErrorAction SilentlyContinue)
        if ($procs.Count -eq 0) { break }
        Start-Sleep -Milliseconds 100
    }
    if ($procs.Count -gt 0) { $procs | Stop-Process -Force; throw "DropShift.Cli processes still running after $case" }
    $parts = @(Get-ChildItem -Recurse $Work -File | Where-Object { $_.Name -match '\.part-[0-9a-f]{32}\.' })
    if ($parts.Count -gt 0) { throw "leftover .part files after ${case}: $($parts.Name -join ', ')" }
}

$Results = New-Object System.Collections.Generic.List[object]
function Record([string]$name, [bool]$ok, [string]$detail) {
    $Results.Add([pscustomobject]@{ Name = $name; Ok = $ok; Detail = $detail })
    if ($ok) { Write-Host ("  ok   " + $name) -ForegroundColor Green }
    else { Write-Host ("  FAIL " + $name + " : " + $detail) -ForegroundColor Red }
}

function Run-Success {
    param([string]$case, [string]$argLine, [scriptblock]$verify)
    $r = Invoke-Cli -ArgString $argLine
    try {
        if ($r.DialogSeen) { throw "unexpected dialog" }
        if ($r.ExitCode -ne 0) { throw "exit code $($r.ExitCode)" }
        & $verify
        Check-Cleanup $case
        Record $case $true ("exit 0, " + $r.ElapsedMs + " ms")
    } catch {
        Record $case $false $_.Exception.Message
    }
}

function Run-MissingEngine {
    param([string]$case, [string]$argLine)
    $r = Invoke-Cli -ArgString $argLine -ExpectDialog "yesno"
    if ($r.DialogSeen -and $r.ExitCode -ne 0) { Record $case $true "missing-engine dialog shown and declined (pending engine install in M4)" }
    else { Record $case $false "expected missing-engine dialog, got exit $($r.ExitCode) dialogSeen=$($r.DialogSeen)" }
    Check-Cleanup $case
}

function Run-Failure {
    param([string]$case, [string]$argLine, [string]$logPattern)
    $r = Invoke-Cli -ArgString $argLine -ExpectDialog "ok"
    $logOk = $false
    $logDir = Join-Path $env:LOCALAPPDATA "DropShift\logs"
    if (Test-Path $logDir) {
        $logFile = Get-ChildItem $logDir -Filter "dropshift-*.log" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($logFile) { $logOk = (Select-String -Path $logFile.FullName -Pattern $logPattern -Quiet) }
    }
    if ($r.DialogSeen -and $r.ExitCode -ne 0 -and $logOk) { Record $case $true "failure dialog shown, logged" }
    else { Record $case $false "exit=$($r.ExitCode) dialogSeen=$($r.DialogSeen) logMatch=$logOk" }
    Check-Cleanup $case
}

# ---------------- setup ----------------

$prefs = Default-Settings
Set-Settings $prefs

Write-Host "CLI: $Cli"
Write-Host ""

# ================================================================ tests

# --- T1 png
$d = Join-Path $Work "t1-png"; $f = Copy-Fixture "img\photo.jpg" $d "photo.jpg"; $h = Get-Hash $f
Run-Success "T1 jpg->png" ('--to png "' + $f + '"') {
    Assert-Magic (Join-Path $d "photo.png") ([byte[]](0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A)) "png"
    if ((Get-Hash $f) -ne $h) { throw "input was modified" }
}

# --- T2 jpg (alpha flattened)
$d = Join-Path $Work "t2-jpg"; $f = Copy-Fixture "img\transparent.png" $d "transparent.png"; $h = Get-Hash $f
Run-Success "T2 png->jpg" ('--to jpg "' + $f + '"') {
    Assert-Magic (Join-Path $d "transparent.jpg") ([byte[]](0xFF,0xD8,0xFF)) "jpeg"
    if ((Get-Hash $f) -ne $h) { throw "input was modified" }
}

# --- T3 webp
$d = Join-Path $Work "t3-webp"; $f = Copy-Fixture "img\photo.jpg" $d "photo.jpg"
Run-Success "T3 jpg->webp" ('--to webp "' + $f + '"') {
    $wb = [IO.File]::ReadAllBytes((Join-Path $d "photo.webp"))
    if ($wb.Length -lt 16 -or $wb[0] -ne 0x52 -or $wb[1] -ne 0x49 -or $wb[2] -ne 0x46 -or $wb[3] -ne 0x46) { throw "webp: bad RIFF header" }
    if ($wb[8] -ne 0x57 -or $wb[9] -ne 0x45 -or $wb[10] -ne 0x42 -or $wb[11] -ne 0x50) { throw "webp: bad WEBP tag" }
}

# --- T4 ico
$d = Join-Path $Work "t4-ico"; $f = Copy-Fixture "img\photo.jpg" $d "photo.jpg"
Run-Success "T4 jpg->ico" ('--to ico "' + $f + '"') {
    Assert-Magic (Join-Path $d "photo.ico") ([byte[]](0x00,0x00,0x01,0x00)) "ico"
    if ((Get-Item (Join-Path $d "photo.ico")).Length -lt 1024) { throw "ico suspiciously small" }
}

# --- T5 EXIF orientation
$d = Join-Path $Work "t5-exif"; $f = Copy-Fixture "img\photo-exif-rotated.jpg" $d "exif.jpg"
Run-Success "T5 exif jpg->jpg" ('--to jpg "' + $f + '"') {
    $s = Get-JpegSize (Join-Path $d "exif (1).jpg")
    if ($s[0] -ne 30 -or $s[1] -ne 60) { throw "expected 30x60 upright output, got $($s[0])x$($s[1])" }
}

# --- T6 images -> one PDF (single invocation, several paths)
$d = Join-Path $Work "t6-imgpdf"
$f1 = Copy-Fixture "img\transparent.png" $d "transparent.png"
$f2 = Copy-Fixture "img\photo.jpg" $d "photo.jpg"
$h1 = Get-Hash $f1; $h2 = Get-Hash $f2
Run-Success "T6 images->pdf" ('--to pdf "' + $f1 + '" "' + $f2 + '"') {
    $out = Join-Path $d "photo.pdf"   # combined output is named after the first file in Explorer natural order
    Assert-Magic $out ([byte[]](0x25,0x50,0x44,0x46)) "pdf"
    if ((Get-PdfPageCount $out) -ne 2) { throw "expected 2 pages" }
    if ((Get-Hash $f1) -ne $h1 -or (Get-Hash $f2) -ne $h2) { throw "input was modified" }
}

# --- T7 md -> pdf (Edge)
$d = Join-Path $Work "t7-md"; $f = Copy-Fixture "markup\table.md" $d "table.md"
Run-Success "T7 md->pdf" ('--to pdf "' + $f + '"') {
    Assert-Magic (Join-Path $d "table.pdf") ([byte[]](0x25,0x50,0x44,0x46)) "pdf"
}

# --- T8 txt -> pdf
$d = Join-Path $Work "t8-txt"; $f = Copy-Fixture "markup\plain.txt" $d "plain.txt"
Run-Success "T8 txt->pdf" ('--to pdf "' + $f + '"') {
    Assert-Magic (Join-Path $d "plain.pdf") ([byte[]](0x25,0x50,0x44,0x46)) "pdf"
}

# --- T9 html -> pdf
$d = Join-Path $Work "t9-html"
$f = Copy-Fixture "markup\with-image.html" $d "with-image.html"
Copy-Fixture "markup\image-sibling.png" $d "image-sibling.png" | Out-Null
Run-Success "T9 html->pdf" ('--to pdf "' + $f + '"') {
    $out = Join-Path $d "with-image.pdf"
    Assert-Magic $out ([byte[]](0x25,0x50,0x44,0x46)) "pdf"
    if ((Get-Item $out).Length -lt 5000) { throw "pdf with image suspiciously small" }
}

# --- T10 docx -> pdf (Mammoth + Edge)
$d = Join-Path $Work "t10-docx"; $f = Copy-Fixture "office\table-image.docx" $d "table-image.docx"
Run-Success "T10 docx->pdf" ('--to pdf "' + $f + '"') {
    Assert-Magic (Join-Path $d "table-image.pdf") ([byte[]](0x25,0x50,0x44,0x46)) "pdf"
}

# --- T11/T12 office (needs LibreOffice/Word: pending M4)
$d = Join-Path $Work "t11-pptx"; $f = Copy-Fixture "office\presentation.pptx" $d "presentation.pptx"
Run-MissingEngine "T11 pptx->pdf (pending M4)" ('--to pdf "' + $f + '"')
$d = Join-Path $Work "t12-xlsx"; $f = Copy-Fixture "office\spreadsheet.xlsx" $d "spreadsheet.xlsx"
Run-MissingEngine "T12 xlsx->pdf (pending M4)" ('--to pdf "' + $f + '"')

# --- T13 pdf-merge (PdfSharpCore reads real PDFs?)
$d = Join-Path $Work "t13-merge"
$f1 = Copy-Fixture "pdf\simple-3pages.pdf" $d "simple-3pages.pdf"
$f2 = Copy-Fixture "pdf\printed-from-browser.pdf" $d "printed-from-browser.pdf"
$h1 = Get-Hash $f1; $h2 = Get-Hash $f2
$r = Invoke-Cli -ArgString ('--to pdf-merge "' + $f1 + '" "' + $f2 + '"') -ExpectDialog "ok"
try {
    if ($r.DialogSeen) { throw "PdfSharpCore could not read the real PDFs (dialog shown)" }
    if ($r.ExitCode -ne 0) { throw "exit $($r.ExitCode)" }
    $out = Join-Path $d "printed-from-browser-merged.pdf"   # natural order: printed-from-browser.pdf < simple-3pages.pdf
    Assert-Magic $out ([byte[]](0x25,0x50,0x44,0x46)) "pdf"
    if ((Get-PdfPageCount $out) -ne 4) { throw "expected 4 pages (3 + 1), got $(Get-PdfPageCount $out)" }
    if ((Get-Hash $f1) -ne $h1 -or (Get-Hash $f2) -ne $h2) { throw "input was modified" }
    Check-Cleanup "t13"
    Record "T13 pdf-merge (3+1 pages)" $true "4 pages, natural order"
} catch {
    Record "T13 pdf-merge" $false $_.Exception.Message
}

# --- T14 pdf-split
$d = Join-Path $Work "t14-split"; $f = Copy-Fixture "pdf\simple-3pages.pdf" $d "simple-3pages.pdf"
Run-Success "T14 pdf-split" ('--to pdf-split "' + $f + '"') {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $d "simple-3pages-split.zip"
    Assert-Magic $zip ([byte[]](0x50,0x4B,0x03,0x04)) "zip"
    $entries = @([IO.Compression.ZipFile]::OpenRead($zip).Entries)
    if ($entries.Count -ne 3) { throw "expected 3 zip entries, got $($entries.Count)" }
}

# --- T15 pdf-rotate
$d = Join-Path $Work "t15-rotate"; $f = Copy-Fixture "pdf\simple-3pages.pdf" $d "simple-3pages.pdf"
Run-Success "T15 pdf-rotate" ('--to pdf-rotate "' + $f + '"') {
    $out = Join-Path $d "simple-3pages-rotated.pdf"
    Assert-Magic $out ([byte[]](0x25,0x50,0x44,0x46)) "pdf"
    if ((Get-PdfPageCount $out) -ne 3) { throw "expected 3 pages" }
}

# --- T16 pdf-extract (defaults = all pages via CLI)
$d = Join-Path $Work "t16-extract"; $f = Copy-Fixture "pdf\simple-3pages.pdf" $d "simple-3pages.pdf"
Run-Success "T16 pdf-extract (all pages)" ('--to pdf-extract "' + $f + '"') {
    $out = Join-Path $d "simple-3pages-extract.pdf"
    Assert-Magic $out ([byte[]](0x25,0x50,0x44,0x46)) "pdf"
    if ((Get-PdfPageCount $out) -ne 3) { throw "expected 3 pages" }
}

# --- T17 pdf-watermark via CLI (no text supplied -> clear failure; real watermark is covered by engine tests)
$d = Join-Path $Work "t17-watermark"; $f = Copy-Fixture "pdf\simple-3pages.pdf" $d "simple-3pages.pdf"
Run-Failure "T17 pdf-watermark (empty text fails clearly)" ('--to pdf-watermark "' + $f + '"') "Watermark text is empty"

# --- T18 docx-md
$d = Join-Path $Work "t18-docxmd"; $f = Copy-Fixture "office\table-image.docx" $d "table-image.docx"
Run-Success "T18 docx->md" ('--to docx-md "' + $f + '"') {
    $md = Get-Content (Join-Path $d "table-image.md") -Raw -Encoding UTF8
    if ($md -notmatch "Cell A1") { throw "table content missing from markdown" }
}

# --- T19 docx-html
$d = Join-Path $Work "t19-docxhtml"; $f = Copy-Fixture "office\arabic.docx" $d "arabic.docx"
Run-Success "T19 docx->html" ('--to docx-html "' + $f + '"') {
    $html = Get-Content (Join-Path $d "arabic.html") -Raw -Encoding UTF8
    if ($html -notmatch "مرحبا") { throw "Arabic text missing from html" }
}

# --- T20 missing ffmpeg (5 targets)
if (-not $SkipMissingEngineChecks) {
    $d = Join-Path $Work "t20-missing-ffmpeg"
    $fake = Copy-Fixture "markup\plain.txt" $d "sample.mp4"   # engine check happens before decode
    foreach ($t in @("mp3","wav","flac","mp4-compressed","gif")) {
        Run-MissingEngine "T20 $t (missing ffmpeg, pending M4)" ('--to ' + $t + ' "' + $fake + '"')
    }
}

# --- T21 missing Ghostscript (3 targets)
if (-not $SkipMissingEngineChecks) {
    $d = Join-Path $Work "t21-missing-gs"; $f = Copy-Fixture "pdf\simple-3pages.pdf" $d "simple-3pages.pdf"
    foreach ($t in @("pdf-compress","pdf-pages-png","pdf-pages-jpg")) {
        Run-MissingEngine "T21 $t (missing Ghostscript, pending M4)" ('--to ' + $t + ' "' + $f + '"')
    }
}

# --- T22 encrypted pdf
$d = Join-Path $Work "t22-encrypted"
$f1 = Copy-Fixture "pdf\encrypted.pdf" $d "encrypted.pdf"
$f2 = Copy-Fixture "pdf\simple-3pages.pdf" $d "simple-3pages.pdf"
$h1 = Get-Hash $f1
Run-Failure "T22 encrypted pdf fails cleanly" ('--to pdf-merge "' + $f1 + '" "' + $f2 + '"') "FAIL"
if ((Get-Hash $f1) -ne $h1) { Record "T22 input intact" $false "encrypted input modified" } else { Record "T22 input intact" $true "" }

# --- T23 conflict policies
$d = Join-Path $Work "t23-conflict"
New-Item -ItemType Directory -Force -Path $d | Out-Null
Copy-Item (Join-Path $Fixtures "img\photo.jpg") (Join-Path $d "photo.jpg") -Force
Set-Content -Path (Join-Path $d "photo.png") -Value "OLD CONTENT" -Encoding UTF8

$prefs.Defaults.ConflictPolicy = "Rename"
Set-Settings $prefs
$r = Invoke-Cli -ArgString ('--to png "' + (Join-Path $d "photo.jpg") + '"')
$old = Get-Content (Join-Path $d "photo.png") -Raw
$ren = Test-Path (Join-Path $d "photo (1).png")
if ($r.ExitCode -eq 0 -and $old.Trim() -eq "OLD CONTENT" -and $ren) { Record "T23 Rename keeps old + writes (1)" $true "" } else { Record "T23 Rename" $false "exit=$($r.ExitCode) old='$old' renamed=$ren" }

$prefs.Defaults.ConflictPolicy = "Overwrite"
Set-Settings $prefs
Remove-Item (Join-Path $d "photo (1).png") -ErrorAction SilentlyContinue
$r = Invoke-Cli -ArgString ('--to png "' + (Join-Path $d "photo.jpg") + '"')
$magicOk = $false
try { Assert-Magic (Join-Path $d "photo.png") ([byte[]](0x89,0x50,0x4E,0x47)) "png"; $magicOk = $true } catch { }
if ($r.ExitCode -eq 0 -and $magicOk) { Record "T23 Overwrite replaces output" $true "" } else { Record "T23 Overwrite" $false "exit=$($r.ExitCode)" }

$prefs.Defaults.ConflictPolicy = "Skip"
Set-Settings $prefs
Set-Content -Path (Join-Path $d "photo.png") -Value "OLD CONTENT" -Encoding UTF8
$r = Invoke-Cli -ArgString ('--to png "' + (Join-Path $d "photo.jpg") + '"')
$old = Get-Content (Join-Path $d "photo.png") -Raw
if ($r.ExitCode -eq 0 -and $old.Trim() -eq "OLD CONTENT") { Record "T23 Skip keeps existing untouched" $true "" } else { Record "T23 Skip" $false "exit=$($r.ExitCode) old='$old'" }

# --- T24 batch collector: 20 single-path processes (Explorer behaviour)
$d = Join-Path $Work "t24-batch"
New-Item -ItemType Directory -Force -Path $d | Out-Null
for ($i = 1; $i -le 20; $i++) {
    Copy-Item (Join-Path $Fixtures "img\photo.jpg") (Join-Path $d ("f{0:00}.jpg" -f $i)) -Force
}
$procs = @()
for ($i = 1; $i -le 20; $i++) {
    $procs += Start-Process -FilePath $Cli -ArgumentList ('--to png "' + (Join-Path $d ("f{0:00}.jpg" -f $i)) + '"') -PassThru
}
$deadline = (Get-Date).AddSeconds(90)
while ((Get-Date) -lt $deadline) {
    $running = @($procs | Where-Object { -not $_.HasExited })
    if ($running.Count -eq 0) { break }
    Start-Sleep -Milliseconds 500
}
@($procs | Where-Object { -not $_.HasExited }) | ForEach-Object { $_.Kill(); $_.WaitForExit() }
$pngs = @(Get-ChildItem $d -Filter "*.png" -ErrorAction SilentlyContinue)
$dups = @(Get-ChildItem $d -Filter "* (*).png" -ErrorAction SilentlyContinue)
$exitCodes = @($procs | ForEach-Object { $_.ExitCode } | Sort-Object | Get-Unique)
if ($pngs.Count -eq 20 -and $dups.Count -eq 0 -and $exitCodes.Count -eq 1 -and $exitCodes[0] -eq 0) {
    Record "T24 batch 20 processes -> 20 outputs, no drops/dups" $true "20 pngs, all exit 0"
} else {
    Record "T24 batch" $false "pngs=$($pngs.Count) dups=$($dups.Count) exitCodes='$($exitCodes -join ',')'"
}
Check-Cleanup "t24"

# --- T25 filename torture
$d = Join-Path $Work "t25-names"
$names = @("spaces & ampersand (paren) [bracket] 'quote'.jpg", "ملف عربي.jpg")
$names += ("n" * 120) + ".jpg"
foreach ($name in $names) {
    $f = Copy-Fixture "img\photo.jpg" $d $name
    $r = Invoke-Cli -ArgString ('--to png "' + $f + '"')
    $out = [IO.Path]::ChangeExtension($f, ".png")
    if ($r.ExitCode -eq 0 -and (Test-Path -LiteralPath $out)) { Record ("T25 name: " + $name.Substring(0, [Math]::Min(30, $name.Length))) $true "" }
    else { Record ("T25 name: " + $name) $false "exit=$($r.ExitCode) out=$out" }
}

# --- T26 same basename, different folders
$d = Join-Path $Work "t26-same"
Copy-Fixture "img\photo.jpg" (Join-Path $d "sub1") "same.jpg" | Out-Null
Copy-Fixture "markup\plain.txt" (Join-Path $d "sub2") "same.txt" | Out-Null
$r1 = Invoke-Cli -ArgString ('--to pdf "' + (Join-Path $d "sub1\same.jpg") + '" "' + (Join-Path $d "sub2\same.txt") + '"')
if ($r1.ExitCode -eq 0 -and (Test-Path (Join-Path $d "sub1\same.pdf")) -and (Test-Path (Join-Path $d "sub2\same.pdf"))) {
    Record "T26 same basename in two dirs -> two outputs" $true ""
} else { Record "T26 same basename" $false "exit=$($r1.ExitCode)" }

# ---------------- final settings + summary ----------------

$prefs.Defaults.ConflictPolicy = "Rename"
$unverified = @("mp3","wav","flac","mp4-compressed","gif","pdf-compress","pdf-pages-png","pdf-pages-jpg")
$prefs.HiddenTargets = $unverified
Set-Settings $prefs

Write-Host ""
$failed = @($Results | Where-Object { -not $_.Ok })
Write-Host ("Total: {0}  Failed: {1}" -f $Results.Count, $failed.Count)
$Results | ForEach-Object { Write-Host ("  [{0}] {1}  {2}" -f ($(if ($_.Ok) { "PASS" } else { "FAIL" })), $_.Name, $_.Detail) }
Write-Host ""
Write-Host ("settings.json left with HiddenTargets = " + ($unverified -join ", "))
if ($failed.Count -gt 0) { exit 1 } else { exit 0 }
