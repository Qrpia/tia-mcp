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

# Build into a staging folder first: a running server (Claude Code / Claude Desktop) locks TiaMcp.exe.
$staging = Join-Path $root 'artifacts\TiaMcp.staging'
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
& dotnet build (Join-Path $root 'src\TiaMcp\TiaMcp.csproj') -c Release -o $staging @extra
if ($LASTEXITCODE -ne 0) { throw "build failed" }

# Siemens DLLs must never end up in the output.
Get-ChildItem $staging -Filter 'Siemens.Engineering*.dll' -ErrorAction SilentlyContinue | Remove-Item -Force

New-Item -ItemType Directory -Force -Path $out | Out-Null
try {
  Copy-Item -Path (Join-Path $staging '*') -Destination $out -Recurse -Force -ErrorAction Stop
  Remove-Item $staging -Recurse -Force
} catch {
  $running = Get-Process -Name 'TiaMcp' -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$out*" }
  Write-Host ""
  Write-Host "Built OK, but $out is in use: the MCP server is running (PID $($running.Id -join ', '))." -ForegroundColor Yellow
  Write-Host "Close Claude Code / Claude Desktop sessions that use the 'tia' server and run build.ps1 again." -ForegroundColor Yellow
  Write-Host "The new build is waiting in $staging" -ForegroundColor Yellow
  exit 3
}

Write-Host ""
Write-Host "Built: $out\TiaMcp.exe" -ForegroundColor Green
Write-Host "Register in Claude Code:"
Write-Host "  claude mcp add tia --scope user -- ""$out\TiaMcp.exe"""
