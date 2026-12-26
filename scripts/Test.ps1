param(
    [Parameter(Mandatory=$true)][string]$LibMpv,
    [string]$FFmpegDirectory,
    [switch]$Large
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$bin = Join-Path $root 'artifacts\tests'
dotnet build (Join-Path $root 'tests\Checks.csproj') -c Release -o $bin
if ($LASTEXITCODE) { throw 'Test build failed.' }
Copy-Item -LiteralPath $LibMpv -Destination (Join-Path $bin 'libmpv-2.dll') -Force
if (-not $FFmpegDirectory) { $FFmpegDirectory = Split-Path $LibMpv -Parent }
foreach ($tool in 'ffmpeg.exe','ffprobe.exe') {
    Copy-Item -LiteralPath (Join-Path $FFmpegDirectory $tool) -Destination $bin -Force
}
$exe = Join-Path $bin 'Checks.exe'
if ($Large) { & $exe large } else { & $exe }
if ($LASTEXITCODE) { throw 'Regression checks failed.' }
foreach ($scenario in '', '-trailer', '-digits', '-digitsfront', '-zeros', '-free', '-media', '-wmv', '-dualwmv', '-mkv', '-mkv-tail', '-mdta', '-renamedmp4', '-renamedwmv', '-renamedmkv') {
    & $exe "stop$scenario"
    if ($LASTEXITCODE -ne 42) { throw 'The interruption was not reached.' }
    & $exe "recover$scenario"
    if ($LASTEXITCODE) { throw 'Recovery failed.' }
}
& $exe ui
if ($LASTEXITCODE) { throw 'UI regression failed.' }
& $exe ui-digits
if ($LASTEXITCODE) { throw 'UI numeric trailer regression failed.' }
& $exe ui-zero
if ($LASTEXITCODE) { throw 'UI zero padding regression failed.' }
& $exe ui-front
if ($LASTEXITCODE) { throw 'UI front index regression failed.' }
& $exe ui-wmv
if ($LASTEXITCODE) { throw 'UI WMV regression failed.' }
& $exe ui-dualwmv
if ($LASTEXITCODE) { throw 'UI dual-index WMV regression failed.' }
& $exe ui-mkv
if ($LASTEXITCODE) { throw 'UI MKV regression failed.' }
& $exe ui-ts
if ($LASTEXITCODE) { throw 'UI TS regression failed.' }
& $exe ui-disguised
if ($LASTEXITCODE) { throw 'UI mislabeled TS regression failed.' }
& $exe ui-avcts
if ($LASTEXITCODE) { throw 'UI AVC TS and MP2 regression failed.' }
& $exe ui-fragment
if ($LASTEXITCODE) { throw 'UI fragmented MP4 regression failed.' }
& $exe ui-mdta
if ($LASTEXITCODE) { throw 'UI mdta regression failed.' }
& $exe ui-mdta-fallback
if ($LASTEXITCODE) { throw 'UI mdta remux regression failed.' }
Write-Host 'All checks passed.'

