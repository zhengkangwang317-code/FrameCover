$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$artifact = Join-Path $root 'artifacts'
$publish = Join-Path $artifact 'publish'
[xml]$project = Get-Content -LiteralPath (Join-Path $root 'src\FrameCover.csproj') -Raw -Encoding UTF8
$version = $project.Project.PropertyGroup.Version
$label = "FrameCover-$version-win-x64"
$stage = Join-Path $artifact ($label + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
dotnet publish (Join-Path $root 'src\FrameCover.csproj') -c Release --self-contained false -o $publish -p:EnableSourceLink=false -p:DebugType=none -p:DebugSymbols=false
if ($LASTEXITCODE) { throw 'Build failed' }
[void][IO.Directory]::CreateDirectory($stage)
foreach ($name in 'FrameCover.exe','FrameCover.dll','FrameCover.runtimeconfig.json','FrameCover.deps.json') {
    Copy-Item -LiteralPath (Join-Path $publish $name) -Destination $stage
}
foreach ($name in 'LICENSE','THIRD-PARTY.md','setup\Setup.ps1','setup\Install.cmd','setup\Uninstall.cmd','setup\README.txt') {
    Copy-Item -LiteralPath (Join-Path $root $name) -Destination $stage
}
$zip = Join-Path $artifact "$label.zip"
Compress-Archive -Path "$stage\*" -DestinationPath $zip -Force
$hash = (Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$zip.sha256" -Value "$hash  $label.zip" -Encoding ASCII
Write-Host "Package $zip"
Write-Host "Staging $stage"
