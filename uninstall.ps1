<#
Removes Amberlight: stops it, takes its hooks out of your Claude Code settings (after a backup),
removes the start-with-Windows entry and deletes %LOCALAPPDATA%\Amberlight.
#>
$ErrorActionPreference = 'Stop'
$appDir = Join-Path $env:LOCALAPPDATA 'Amberlight'

Get-Process Amberlight -ErrorAction SilentlyContinue | Stop-Process -Force

$node = (Get-Command node -ErrorAction SilentlyContinue).Source
if ($node) {
    & $node (Join-Path $PSScriptRoot 'install\settings.js') remove
    if ($LASTEXITCODE) { throw 'Could not update your Claude Code settings (see the message above).' }
}
else {
    Write-Warning 'Node.js not found: remove the hooks that mention amberlight-hook.js from ~/.claude/settings.json by hand.'
}

Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name Amberlight -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500
Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue

'Amberlight is removed. If you pinned it, right-click its taskbar icon and choose Unpin from taskbar.'
