<#
Builds the app together with tests\AttentionTests.cs and runs every test. Needs nothing but the C# compiler that
ships with Windows (see build.ps1). The tests use a scratch data folder and made-up sessions; the real one is never touched.

    .\test.ps1
    node tests\hook-test.js      # the hook's states, run separately
#>
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc." }
$out = Join-Path $PSScriptRoot 'obj\test'
New-Item -ItemType Directory -Force $out | Out-Null
$exe = Join-Path $out 'AmberlightTests.exe'
$refs = '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll', '/r:System.Core.dll'
& $csc /nologo /target:exe /main:Amberlight.Tests "/out:$exe" @refs (Join-Path $PSScriptRoot 'src\Amberlight.cs') (Join-Path $PSScriptRoot 'tests\AttentionTests.cs')
if ($LASTEXITCODE) { throw 'Compile failed.' }
& $exe
exit $LASTEXITCODE
