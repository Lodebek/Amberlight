<#
Installs (or updates) Amberlight for the current user. Nothing here needs admin.

  1. Builds Amberlight.exe into %LOCALAPPDATA%\Amberlight
  2. Copies the hook script next to it
  3. Adds the hooks to your Claude Code settings (~/.claude/settings.json), after backing it up
  4. Starts Amberlight

    .\install.ps1                     # install or update
    .\install.ps1 -StartWithWindows   # ...and start it when you sign in
#>
param([switch]$StartWithWindows)
$ErrorActionPreference = 'Stop'

$appDir = Join-Path $env:LOCALAPPDATA 'Amberlight'
$exe    = Join-Path $appDir 'Amberlight.exe'
$hook   = Join-Path $appDir 'amberlight-hook.js'

$node = (Get-Command node -ErrorAction SilentlyContinue).Source
if (-not $node) { throw 'Node.js is required (it runs the hook). Install it from https://nodejs.org, then run this again.' }

# Replace a running copy.
Get-Process Amberlight -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

& (Join-Path $PSScriptRoot 'build.ps1') -OutDir $appDir
Copy-Item (Join-Path $PSScriptRoot 'hook\amberlight-hook.js') $hook -Force

& $node (Join-Path $PSScriptRoot 'install\settings.js') add $node $hook
if ($LASTEXITCODE) { throw 'Could not update your Claude Code settings (see the message above).' }

if ($StartWithWindows) {
    Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name Amberlight -Value "`"$exe`" --min"
    'Amberlight will start when you sign in.'
}

Start-Process $exe
@"

Amberlight is running from $appDir.
- Right-click its taskbar button and choose 'Pin to taskbar'.
- Claude Code sessions show up the next time they do something (send any message).
"@
