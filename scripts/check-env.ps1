<#
.SYNOPSIS
  Checks (read-only) whether this Windows PC is ready for TiaMcp: TIA Portal V20, Openness,
  membership in "Siemens TIA Openness", .NET SDK / .NET Framework 4.8, Claude Code.
  Changes nothing.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\check-env.ps1
#>
$ErrorActionPreference = 'Continue'
$problems = New-Object System.Collections.Generic.List[string]

function Ok($msg)   { Write-Host "[OK]   $msg" -ForegroundColor Green }
function Bad($msg)  { Write-Host "[FAIL] $msg" -ForegroundColor Red; $problems.Add($msg) }
function Info($msg) { Write-Host "       $msg" }

Write-Host "== TIA Portal V20 =="
$installDir = $null
$keys = @(
  'HKLM:\SOFTWARE\Siemens\Automation\InstalledApps\Totally Integrated Automation Portal V20',
  'HKLM:\SOFTWARE\Siemens\Automation\_InstalledSW\TIAP20\Global'
)
foreach ($k in $keys) {
  if (Test-Path $k) {
    $p = Get-ItemProperty $k
    $v = $p.INSTALLPATH; if (-not $v) { $v = $p.Path }
    if ($v) { $installDir = $v.Trim('"'); Info "registry $k -> $installDir"; break }
  }
}
if ($env:TiaPortalLocation) { Info "env TiaPortalLocation = $env:TiaPortalLocation"; if (-not $installDir) { $installDir = $env:TiaPortalLocation } }
if (-not $installDir -and (Test-Path 'C:\Program Files\Siemens\Automation\Portal V20')) { $installDir = 'C:\Program Files\Siemens\Automation\Portal V20' }
if ($installDir -and (Test-Path $installDir)) { Ok "TIA Portal V20 folder: $installDir" } else { Bad "TIA Portal V20 installation not found" }

Write-Host "`n== Openness =="
$opennessKey = 'HKLM:\SOFTWARE\Siemens\Automation\Openness'
if (Test-Path $opennessKey) {
  Get-ChildItem $opennessKey | ForEach-Object { Info "Openness registry version: $($_.PSChildName)" }
} else { Info "no $opennessKey key" }
$apiDir = $null
foreach ($sub in @('PublicAPI\V20\net48', 'PublicAPI\V20')) {
  if ($installDir) {
    $d = Join-Path $installDir $sub
    if ((Test-Path (Join-Path $d 'Siemens.Engineering.dll')) -or (Test-Path (Join-Path $d 'Siemens.Engineering.Base.dll'))) { $apiDir = $d; break }
  }
}
if ($apiDir) {
  Ok "Openness assemblies: $apiDir"
  Get-ChildItem -Path $apiDir -Filter 'Siemens.Engineering*.dll' | ForEach-Object {
    $asmVer = try { [Reflection.AssemblyName]::GetAssemblyName($_.FullName).Version } catch { '?' }
    Info ("{0}  file {1}  assembly {2}" -f $_.Name, $_.VersionInfo.FileVersion, $asmVer)
  }
} else {
  Bad "Siemens.Engineering.dll not found under PublicAPI\V20: TIA Openness is not installed. Run the TIA V20 setup again, choose 'Modify' and select the 'TIA Openness' option"
  if ($installDir) { Get-ChildItem -Path (Join-Path $installDir 'PublicAPI') -Recurse -Filter '*.dll' -ErrorAction SilentlyContinue | ForEach-Object { Info "found: $($_.FullName)" } }
}

Write-Host "`n== Windows group 'Siemens TIA Openness' =="
$user = "$env:USERDOMAIN\$env:USERNAME"
Info "user: $user"
$inGroup = (whoami /groups) -match 'Siemens TIA Openness'
if ($inGroup) { Ok "current logon token contains 'Siemens TIA Openness'" }
else {
  $members = $null
  try { $members = net localgroup "Siemens TIA Openness" 2>$null } catch { }
  if ($members -and ($members -match [regex]::Escape($env:USERNAME))) {
    Bad "user is in the group, but this logon session does not have it yet: log off and on again"
  } else {
    Bad "user is NOT in 'Siemens TIA Openness'. As admin: net localgroup ""Siemens TIA Openness"" ""$user"" /add  then log off/on"
  }
}

Write-Host "`n== Build tools =="
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnet) {
  $sdks = & dotnet --list-sdks
  if ($sdks) { Ok ".NET SDK: $($sdks -join '; ')" } else { Bad ".NET SDK not installed (runtime only). Install .NET 8 SDK: winget install Microsoft.DotNet.SDK.8" }
} else { Bad "dotnet not found. Install .NET 8 SDK: winget install Microsoft.DotNet.SDK.8" }
$release = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue).Release
if ($release -ge 528040) { Ok ".NET Framework 4.8+ runtime (release $release)" } else { Bad ".NET Framework 4.8 runtime missing (release $release)" }
$git = Get-Command git -ErrorAction SilentlyContinue
if ($git) { Ok "git: $(& git --version)" } else { Info "git not found (needed only to clone the repo)" }
$claude = Get-Command claude -ErrorAction SilentlyContinue
if ($claude) { Ok "Claude Code: $(& claude --version)" } else { Info "claude CLI not found (needed to register the server)" }

Write-Host "`n== TIA Portal running? =="
$procs = Get-Process -Name 'Siemens.Automation.Portal' -ErrorAction SilentlyContinue
if ($procs) { $procs | ForEach-Object { Info "TIA Portal process id $($_.Id)" } } else { Info "TIA Portal is not running" }

Write-Host ""
if ($problems.Count -eq 0) { Write-Host "READY" -ForegroundColor Green; exit 0 }
Write-Host "NOT READY:" -ForegroundColor Red
$problems | ForEach-Object { Write-Host " - $_" -ForegroundColor Red }
exit 1
