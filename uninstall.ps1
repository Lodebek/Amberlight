<#
Removes Amberlight: stops it, takes its hooks out of your Claude Code settings (after a backup),
removes the start-with-Windows entry and the browser helper's registry entries, and deletes %LOCALAPPDATA%\Amberlight.
#>
$ErrorActionPreference = 'Stop'
$appDir = Join-Path $env:LOCALAPPDATA 'Amberlight'

$exe = Join-Path $appDir 'Amberlight.exe'
# Ask a running copy to exit cleanly first (an old copy ignores --quit), then force-stop what is left.
if (Test-Path $exe) {
    $asked = @(Get-Process Amberlight -ErrorAction SilentlyContinue)
    if ($asked.Count) {
        Start-Process $exe -ArgumentList '--quit' -Wait
        foreach ($p in $asked) { [void]$p.WaitForExit(4000) }
    }
}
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
foreach ($vendor in 'Google\Chrome', 'Microsoft\Edge', 'BraveSoftware\Brave-Browser') {
    Remove-Item "HKCU:\Software\$vendor\NativeMessagingHosts\com.lodebek.amberlight" -ErrorAction SilentlyContinue
}
Get-CimInstance Win32_Process -Filter "Name='node.exe'" | Where-Object { $_.CommandLine -like '*amberlight-browser-host.js*' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 500
Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue

'Amberlight is removed. If you pinned it, right-click its taskbar icon and choose Unpin from taskbar.'
'If you loaded the browser extension, remove "Amberlight for browser chats" on the browser''s extensions page.'
