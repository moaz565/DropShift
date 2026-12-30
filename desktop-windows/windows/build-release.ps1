<#
  Builds GitHub-ready release artifacts for DropShift (Windows x64) into .\dist\

    .\build-release.ps1                 builds framework-dependent single-file exes + zip
    .\build-release.ps1 -SelfContained  bundles the .NET 8 runtime (no runtime install needed)
    .\build-release.ps1 -Version 1.0.0  tags the zip filename (default: 1.0.0)
#>
param(
    [switch]$SelfContained,
    [string]$Version = "1.0.0"
)
$ErrorActionPreference = "Stop"

$DesktopRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$RepoRoot    = (Resolve-Path (Join-Path $DesktopRoot "..")).Path
$DistRoot    = Join-Path $RepoRoot "dist"
$Variant     = if ($SelfContained) { "win-x64-self-contained" } else { "win-x64" }
$StageDir    = Join-Path $DistRoot "DropShift-$Version-$Variant"
$ZipPath     = Join-Path $DistRoot "DropShift-$Version-$Variant.zip"

if (Test-Path $StageDir) { Remove-Item -Recurse -Force $StageDir }
if (Test-Path $ZipPath)  { Remove-Item -Force $ZipPath }
New-Item -ItemType Directory -Force -Path $StageDir | Out-Null

$sc = if ($SelfContained) { "true" } else { "false" }
foreach ($proj in @("DropShift.Cli", "DropShift.App")) {
    Write-Host "Publishing $proj ($Variant) ..."
    dotnet publish "$DesktopRoot\src\$proj\$proj.csproj" -c Release -r win-x64 --self-contained $sc -o $StageDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $proj" }
}

Copy-Item (Join-Path $DesktopRoot "windows\install.ps1") $StageDir
Copy-Item (Join-Path $DesktopRoot "windows\uninstall.ps1") $StageDir
Copy-Item (Join-Path $RepoRoot "README.md") $StageDir

# Remove debug symbols from release zip to keep it clean and small
Get-ChildItem $StageDir -Filter "*.pdb" | Remove-Item -Force

Write-Host "Creating $ZipPath ..."
Compress-Archive -Path "$StageDir\*" -DestinationPath $ZipPath -Force

$zipSize = (Get-Item $ZipPath).Length / 1MB
Write-Host ""
Write-Host ("Release ready: {0} ({1:F2} MB)" -f $ZipPath, $zipSize)
Get-ChildItem $StageDir -File | Select-Object Name, @{N="SizeMB";E={"{0:F2}" -f ($_.Length / 1MB)}} | Format-Table -AutoSize
