<#
Builds Amberlight.exe from src\Amberlight.cs with the C# compiler that ships with Windows
(.NET Framework 4.8). No SDK or Visual Studio needed.

    .\build.ps1                  # writes .\bin\Amberlight.exe
    .\build.ps1 -OutDir <folder>
#>
param([string]$OutDir = (Join-Path $PSScriptRoot 'bin'))
$ErrorActionPreference = 'Stop'

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc. It is part of .NET Framework 4.8, which Windows 10 and 11 include." }

$src  = Join-Path $PSScriptRoot 'src\Amberlight.cs'
$exe  = Join-Path $OutDir 'Amberlight.exe'
$refs = '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll', '/r:System.Core.dll'
$tmp  = Join-Path ([IO.Path]::GetTempPath()) ('amberlight-build-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $OutDir, $tmp | Out-Null

try {
    # Pass 1 builds a throwaway copy that draws the app icon; pass 2 embeds that icon.
    $maker = Join-Path $tmp 'icon-maker.exe'
    $ico   = Join-Path $tmp 'amberlight.ico'
    & $csc /nologo /target:winexe /optimize+ "/out:$maker" @refs $src
    if ($LASTEXITCODE) { throw 'Compile failed.' }
    Start-Process $maker -ArgumentList '--make-icon', "`"$ico`"" -Wait
    & $csc /nologo /target:winexe /optimize+ "/out:$exe" "/win32icon:$ico" @refs $src
    if ($LASTEXITCODE) { throw 'Compile failed.' }
}
finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }

"Built $exe"
