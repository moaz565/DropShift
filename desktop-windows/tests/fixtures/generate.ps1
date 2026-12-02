<#
  Generates the DropShift test fixtures into tests\fixtures\output (git-ignored).
  The fixtures are small and deterministic; see README.md next to this file for the expected
  properties of each one. Media fixtures (mp4/mp3/wav/gif) are only produced when ffmpeg is
  installed, and word-export.pdf only when LibreOffice/Word exists — the generator says so.
#>
param(
    [string]$OutputDir = (Join-Path $PSScriptRoot "output")
)
$ErrorActionPreference = "Stop"
$proj = Join-Path $PSScriptRoot "..\DropShift.FixtureGen\DropShift.FixtureGen.csproj"
dotnet run --project $proj -c Release -- $OutputDir
if ($LASTEXITCODE -ne 0) { throw "Fixture generator failed (exit $LASTEXITCODE)" }
