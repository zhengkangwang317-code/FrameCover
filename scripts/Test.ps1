param(
    [Parameter(Mandatory=$true)][string]$LibMpv,
    [switch]$Large
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$bin = Join-Path $root 'artifacts\tests'
dotnet build (Join-Path $root 'tests\Checks.csproj') -c Release -o $bin
if ($LASTEXITCODE) { throw 'Test build failed.' }
Copy-Item -LiteralPath $LibMpv -Destination (Join-Path $bin 'libmpv-2.dll') -Force
$exe = Join-Path $bin 'Checks.exe'
if ($Large) { & $exe large } else { & $exe }
if ($LASTEXITCODE) { throw 'Regression checks failed.' }
foreach ($scenario in '', '-trailer', '-zeros', '-free', '-media', '-wmv') {
    & $exe "stop$scenario"
    if ($LASTEXITCODE -ne 42) { throw 'The interruption was not reached.' }
    & $exe "recover$scenario"
    if ($LASTEXITCODE) { throw 'Recovery failed.' }
}
& $exe ui
if ($LASTEXITCODE) { throw 'UI regression failed.' }
& $exe ui-zero
if ($LASTEXITCODE) { throw 'UI zero padding regression failed.' }
& $exe ui-front
if ($LASTEXITCODE) { throw 'UI front index regression failed.' }
& $exe ui-wmv
if ($LASTEXITCODE) { throw 'UI WMV regression failed.' }
Write-Host 'All checks passed.'

