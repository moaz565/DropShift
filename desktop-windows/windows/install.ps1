<#
  Builds and installs DropShift for the CURRENT USER (no admin needed).

    .\install.ps1                 build + install + register the right-click menu
    .\install.ps1 -ClassicMenu    also show the full classic right-click menu on Windows 11 (restarts Explorer)
    .\install.ps1 -SelfContained  bundle the .NET runtime (bigger files, no runtime dependency)
    .\install.ps1 -SkipBuild      only re-register the right-click menu from the existing install

  Nothing is left running: no service, no startup entry, no scheduled task, no tray icon.
#>
param(
    [switch]$ClassicMenu,
    [switch]$SelfContained,
    [switch]$SkipBuild
)
$ErrorActionPreference = "Stop"

$Root       = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$InstallDir = Join-Path $env:LOCALAPPDATA "DropShift"
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

if (-not $SkipBuild) {
    $sc = if ($SelfContained) { "true" } else { "false" }
    foreach ($proj in @("DropShift.Cli", "DropShift.App")) {
        Write-Host "Publishing $proj ..."
        dotnet publish "$Root\src\$proj\$proj.csproj" -c Release -r win-x64 --self-contained $sc -o $InstallDir
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $proj (is DropShift running? close it and retry)" }
    }
}

$cli = Join-Path $InstallDir "DropShift.Cli.exe"
if (-not (Test-Path $cli)) { throw "DropShift.Cli.exe not found in $InstallDir" }

# DropShift.Cli is a WinExe, so Start-Process -Wait is needed to get its exit code.
$p = Start-Process -FilePath $cli -ArgumentList "--install-menu", "--quiet" -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Registering the right-click menu failed (exit $($p.ExitCode)). See $env:LOCALAPPDATA\DropShift\logs" }

if ($ClassicMenu) {
    Start-Process -FilePath $cli -ArgumentList "--classic-menu", "on", "--quiet" -Wait | Out-Null
    Write-Host "Restarting Explorer to apply the classic menu ..."
    Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue   # Windows restarts the shell by itself
}

Write-Host ""
Write-Host "DropShift installed to $InstallDir"
Write-Host "Right-click a file -> 'Convert with DropShift'  (Windows 11: under 'Show more options' unless -ClassicMenu was used)."
Write-Host "Settings: run $InstallDir\DropShift.App.exe"
Write-Host "Check engines: $cli --probe"
