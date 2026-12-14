<#
.SYNOPSIS
  Checks that every type and member declared in the compile-only stub (stubs/Siemens.Engineering)
  exists in the real Siemens.Engineering.dll of TIA Portal V20 (same namespace, name and signature).
  Run it after every change to the stub. Skips cleanly (exit 0) when TIA Portal V20 Openness is not installed.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\audit-stub.ps1
  powershell -ExecutionPolicy Bypass -File scripts\audit-stub.ps1 -RealDll "C:\Program Files\Siemens\Automation\Portal V20\PublicAPI\V20\Siemens.Engineering.dll"
#>
param(
  [string]$RealDll = ""
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if (-not $RealDll) {
  $candidates = @()
  if ($env:TiaPublicApiDir) { $candidates += (Join-Path $env:TiaPublicApiDir 'Siemens.Engineering.dll') }
  $installDirs = @()
  if ($env:TiaPortalLocation) { $installDirs += $env:TiaPortalLocation }
  $installDirs += 'C:\Program Files\Siemens\Automation\Portal V20'
  foreach ($d in $installDirs) {
    $candidates += (Join-Path $d 'PublicAPI\V20\net48\Siemens.Engineering.dll')
    $candidates += (Join-Path $d 'PublicAPI\V20\Siemens.Engineering.dll')
  }
  $RealDll = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $RealDll -or -not (Test-Path $RealDll)) {
  Write-Host "SKIPPED: TIA Portal V20 Openness (Siemens.Engineering.dll) not found on this computer." -ForegroundColor Yellow
  exit 0
}

& dotnet build (Join-Path $root 'stubs\Siemens.Engineering\Siemens.Engineering.csproj') -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "stub build failed" }
& dotnet build (Join-Path $root 'tools\StubAudit\StubAudit.csproj') -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "StubAudit build failed" }

$stub = Join-Path $root 'stubs\Siemens.Engineering\bin\Release\net48\Siemens.Engineering.dll'
$tool = Join-Path $root 'tools\StubAudit\bin\Release\net48\StubAudit.exe'
& $tool $stub $RealDll
exit $LASTEXITCODE
