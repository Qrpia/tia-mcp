<#
.SYNOPSIS
  Builds TiaMcp (Release, x64) against the TIA Portal V20 Openness DLLs installed on this PC
  and publishes it to .\artifacts\TiaMcp.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\build.ps1
  powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -TiaPublicApiDir "D:\Siemens\Portal V20\PublicAPI\V20"
#>
param(
  [string]$TiaPublicApiDir = ""
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'artifacts\TiaMcp'

$extra = @('/p:RequireOpenness=true')
if ($TiaPublicApiDir) { $extra += "/p:TiaPublicApiDir=$TiaPublicApiDir" }

& dotnet build (Join-Path $root 'src\TiaMcp\TiaMcp.csproj') -c Release -o $out @extra
if ($LASTEXITCODE -ne 0) { throw "build failed" }

# Siemens DLLs must never end up in the output.
Get-ChildItem $out -Filter 'Siemens.Engineering*.dll' -ErrorAction SilentlyContinue | Remove-Item -Force

Write-Host ""
Write-Host "Built: $out\TiaMcp.exe" -ForegroundColor Green
Write-Host "Register in Claude Code:"
Write-Host "  claude mcp add tia --scope user -- ""$out\TiaMcp.exe"""
