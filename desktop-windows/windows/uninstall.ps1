<#
  Removes DropShift for the CURRENT USER (no admin needed).

    .\uninstall.ps1                 Default: removes DropShift's registry entries and installed binaries/caches,
                                    while keeping settings.json (%APPDATA%\DropShift) and logs\.
    .\uninstall.ps1 -RemoveData     Complete removal: also deletes settings.json and logs\.
    .\uninstall.ps1 -ClassicMenuOff also restore the default Windows 11 right-click menu (restarts Explorer).
    .\uninstall.ps1 -WhatIf         show what would be deleted, change nothing.

  Only DropShift's own keys and folders are touched. Nothing else is deleted, no process is killed.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [switch]$RemoveData,
    [switch]$ClassicMenuOff
)
$ErrorActionPreference = "Stop"

$InstallDir  = Join-Path $env:LOCALAPPDATA "DropShift"
$SettingsDir = Join-Path $env:APPDATA "DropShift"
$cli         = Join-Path $InstallDir "DropShift.Cli.exe"

# Process.Path throws on a 32/64-bit mismatch (or if the process exits mid-check).
# A throw is treated as "might be ours" so we refuse instead of deleting under a live process.
function Get-DropShiftProcesses {
    $hits = @()
    foreach ($p in @(Get-Process -Name "DropShift.Cli", "DropShift.App" -ErrorAction SilentlyContinue)) {
        $path = $null
        $unreadable = $false
        try { $path = $p.Path } catch { $unreadable = $true }
        if ($unreadable -or ($path -and $path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase))) {
            $hits += $p
        }
    }
    return $hits
}

# 1. Refuse to continue if DropShift itself is still running (never kill anything).
$running = @(Get-DropShiftProcesses)
if ($running.Count -gt 0) {
    throw "DropShift is still running (PID $($running.Id -join ', ')). Close it and run this script again."
}

# 2. Remove the registry entries FIRST, using the installed CLI. If this fails, stop before deleting the exe,
#    otherwise the keys would be orphaned with no tool left to remove them.
if (Test-Path $cli) {
    if ($PSCmdlet.ShouldProcess("HKCU DropShift context-menu keys", "Remove")) {
        $p = Start-Process -FilePath $cli -ArgumentList "--uninstall-menu", "--quiet" -Wait -PassThru
        if ($p.ExitCode -ne 0) {
            throw "Removing the right-click menu failed (exit $($p.ExitCode)). Nothing was deleted. See $InstallDir\logs"
        }
        if ($ClassicMenuOff) {
            Start-Process -FilePath $cli -ArgumentList "--classic-menu", "off", "--quiet" -Wait | Out-Null
            Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue   # Windows restarts the shell by itself
        }
    }
} else {
    Write-Warning "DropShift.Cli.exe not found in $InstallDir, so the registry entries cannot be removed automatically."
}

# 3. Remove files.
if (Test-Path $InstallDir) {
    if ($RemoveData) {
        if ($PSCmdlet.ShouldProcess($InstallDir, "Delete folder and everything in it")) {
            Remove-Item -Recurse -Force $InstallDir
        }
    } else {
        # Program files and DropShift-owned caches (engines, lo-profile); keep logs\ .
        Get-ChildItem -LiteralPath $InstallDir -Force |
            Where-Object { $_.Name -ne "logs" } |
            ForEach-Object {
                if ($PSCmdlet.ShouldProcess($_.FullName, "Delete")) {
                    Remove-Item -LiteralPath $_.FullName -Recurse -Force
                }
            }
    }
}

if ($RemoveData -and (Test-Path $SettingsDir)) {
    if ($PSCmdlet.ShouldProcess($SettingsDir, "Delete folder and everything in it")) {
        Remove-Item -Recurse -Force $SettingsDir
    }
}

Write-Host "DropShift removed."
if (-not $RemoveData) {
    Write-Host "Kept: $SettingsDir (settings.json) and $InstallDir\logs. Pass -RemoveData to delete them too."
}

# Things DropShift does NOT remove (it did not install them as part of itself):
$classicKey = "HKCU:\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}"
if ((-not $ClassicMenuOff) -and (Test-Path $classicKey)) {
    Write-Host "Note: the Windows 11 classic right-click menu tweak is still on. Run again with -ClassicMenuOff to undo it (restarts Explorer)."
}
Write-Host "Note: engines installed through winget (ffmpeg, mutool, LibreOffice) and Ghostscript stay installed. Remove them yourself if you want, e.g.:"
Write-Host "      winget uninstall --id Gyan.FFmpeg -e ; winget uninstall --id ArtifexSoftware.mutool -e ; winget uninstall --id TheDocumentFoundation.LibreOffice -e"
