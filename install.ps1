<#
Installs (or updates) Amberlight for the current user. Nothing here needs admin.

  1. Builds Amberlight.exe into %LOCALAPPDATA%\Amberlight
  2. Copies the hook script next to it
  3. Adds the hooks to your Claude Code settings (~/.claude/settings.json), after backing it up
  4. Copies the browser extension and registers its helper for Chrome, Edge and Brave (HKCU)
  5. Starts Amberlight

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
# Ask a running copy to exit cleanly first (an old copy ignores --quit), then force-stop what is left.
if (Test-Path $exe) {
    $asked = @(Get-Process Amberlight -ErrorAction SilentlyContinue)
    if ($asked.Count) {
        Start-Process $exe -ArgumentList '--quit' -Wait
        foreach ($p in $asked) { [void]$p.WaitForExit(4000) }
    }
}
Get-Process Amberlight -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

& (Join-Path $PSScriptRoot 'build.ps1') -OutDir $appDir
Copy-Item (Join-Path $PSScriptRoot 'hook\amberlight-hook.js') $hook -Force

& $node (Join-Path $PSScriptRoot 'install\settings.js') add $node $hook
if ($LASTEXITCODE) { throw 'Could not update your Claude Code settings (see the message above).' }

# Browser chats (optional): the extension in $appDir\extension starts this helper through the browser's
# native messaging, which looks it up in a per-user registry entry.
$hostName     = 'com.lodebek.amberlight'
$hostBat      = Join-Path $appDir 'amberlight-browser-host.bat'
$hostManifest = Join-Path $appDir "$hostName.json"
$extDir       = Join-Path $appDir 'extension'
Copy-Item (Join-Path $PSScriptRoot 'hook\amberlight-browser-host.js') $appDir -Force
if (Test-Path $extDir) { Remove-Item $extDir -Recurse -Force }
Copy-Item (Join-Path $PSScriptRoot 'extension') $extDir -Recurse
[IO.File]::WriteAllText($hostBat, "@echo off`r`n`"$node`" `"%~dp0amberlight-browser-host.js`" %*`r`n")
$manifest = [ordered]@{
    name = $hostName; description = 'Amberlight browser helper'; path = $hostBat; type = 'stdio'
    allowed_origins = @('chrome-extension://ghcljplecedneioaghijgbeffhjbaale/') # fixed by "key" in extension\manifest.json
}
[IO.File]::WriteAllText($hostManifest, ($manifest | ConvertTo-Json)) # no byte-order mark: browsers reject one
foreach ($vendor in 'Google\Chrome', 'Microsoft\Edge', 'BraveSoftware\Brave-Browser') {
    if (Test-Path "HKCU:\Software\$vendor") {
        New-Item "HKCU:\Software\$vendor\NativeMessagingHosts\$hostName" -Value $hostManifest -Force | Out-Null
    }
}

if ($StartWithWindows) {
    Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name Amberlight -Value "`"$exe`" --min"
    'Amberlight will start when you sign in.'
}

Start-Process $exe
@"

Amberlight is running from $appDir.
- Right-click its taskbar button and choose 'Pin to taskbar'.
- Claude Code sessions show up the next time they do something (send any message).
- For AI chat tabs (Claude, ChatGPT, Gemini, Grok...) in Chrome, Edge or Brave: open the browser's extensions page, turn on
  Developer mode, choose 'Load unpacked' and pick $extDir
"@
