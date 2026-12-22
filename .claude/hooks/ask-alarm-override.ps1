# PreToolUse hook for import_scl / import_block_xml.
# The switches below turn off a Program_Alarm protection of the server, so the user must confirm each such call.
# ASCII only: Windows PowerShell 5.1 reads a script without BOM in the ANSI code page.
$ErrorActionPreference = 'Stop'
try {
  $call = [Console]::In.ReadToEnd() | ConvertFrom-Json
  $used = @('allow_unverified', 'accept_alarm_settings_reset') | Where-Object { "$($call.tool_input.$_)" -eq 'true' }
  if ($used) {
    @{
      hookSpecificOutput = @{
        hookEventName            = 'PreToolUse'
        permissionDecision       = 'ask'
        permissionDecisionReason = "Ten import wylacza ochrone Program_Alarm ($($used -join ', ')). Teksty, klasa lub priorytet alarmow moga zostac utracone."
      }
    } | ConvertTo-Json -Depth 5 -Compress
  }
  exit 0
} catch {
  [Console]::Error.WriteLine("ask-alarm-override: $($_.Exception.Message)")
  exit 2
}
