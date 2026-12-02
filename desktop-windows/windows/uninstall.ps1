<#
    .\uninstall.ps1                 remove the right-click menu only
    .\uninstall.ps1 -RemoveFiles    also delete %LOCALAPPDATA%\DropShift (program files, logs)
    .\uninstall.ps1 -RemoveSettings also delete %APPDATA%\DropShift (settings.json)
    .\uninstall.ps1 -ClassicMenuOff restore the default Windows 11 right-click menu (restarts Explorer)
#>
param(
    [switch]$RemoveFiles,
    [switch]$RemoveSettings,
    [switch]$ClassicMenuOff
)
$ErrorActionPreference = "Stop"
$InstallDir = Join-Path $env:LOCALAPPDATA "DropShift"
$cli = Join-Path $InstallDir "DropShift.Cli.exe"

if (Test-Path $cli) {
    Start-Process -FilePath $cli -ArgumentList "--uninstall-menu", "--quiet" -Wait | Out-Null
    if ($ClassicMenuOff) {
        Start-Process -FilePath $cli -ArgumentList "--classic-menu", "off", "--quiet" -Wait | Out-Null
        Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
    }
} else {
    Write-Warning "DropShift.Cli.exe not found; cannot remove registry entries automatically."
}

if ($RemoveFiles)    { Remove-Item -Recurse -Force $InstallDir -ErrorAction SilentlyContinue }
if ($RemoveSettings) { Remove-Item -Recurse -Force (Join-Path $env:APPDATA "DropShift") -ErrorAction SilentlyContinue }
Write-Host "DropShift right-click menu removed."
