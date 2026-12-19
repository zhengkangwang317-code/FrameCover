# SPDX-License-Identifier: GPL-3.0-or-later
[CmdletBinding()]
param(
    [string]$Destination,
    [string]$LibMpv,
    [string]$FFmpegDirectory,
    [switch]$Uninstall,
    [switch]$Portable
)
$ErrorActionPreference = 'Stop'
if (-not [Environment]::Is64BitProcess) { throw '请使用 64 位 Windows PowerShell。' }
if (-not $Destination) {
    if ($Uninstall) { $Destination = $PSScriptRoot }
    elseif (Test-Path -LiteralPath 'D:\') { $Destination = 'D:\Programs\FrameCover' }
    else { $Destination = Join-Path $env:LOCALAPPDATA 'Programs\FrameCover' }
}
$base = [IO.Path]::GetFullPath($Destination).TrimEnd('\')
if ($base -notmatch '^[A-Za-z]:\\.+') { throw '请使用本地独立安装目录。' }
$app = Join-Path $base 'FrameCover.exe'
$marker = Join-Path $base 'FrameCover.install'
$keys = foreach ($ext in '.mp4','.mkv','.wmv','.ts') { "HKCU:\Software\Classes\SystemFileAssociations\$ext\shell\FrameCover" }
$command = '"' + $app + '" "%1"'
$link = Join-Path ([Environment]::GetFolderPath('Programs')) '视频封面.lnk'
$ws = New-Object -ComObject WScript.Shell
$files = @('FrameCover.exe','FrameCover.dll','FrameCover.deps.json','FrameCover.runtimeconfig.json',
           'LICENSE','THIRD-PARTY.md','README.txt','Setup.ps1','Uninstall.cmd')
$decoder = Join-Path $base 'libmpv-2.dll'
$dllHash = '44AF8B7F5FF45CF50DB49B9866FE9238E84C4D935122576C4C6F7CE859226E8A'
$tools = @{
    'ffmpeg.exe'  = 'ED8F66CB877087A96F5BBB40A2944F0E764F2AD8870D5CB647360D912E62BC07'
    'ffprobe.exe' = 'DF0199F606FAA88E9AD192732A7C3987ACFB647663534C297772E17730611A08'
}
function Test-FrameCoverTools([string]$Folder) {
    foreach ($file in $tools.Keys) {
        $tool = Join-Path $Folder $file
        if (-not (Test-Path -LiteralPath $tool -PathType Leaf) -or (Get-FileHash -LiteralPath $tool).Hash -ne $tools[$file]) { return $false }
    }
    return $true
}
function Test-Decoder([string]$FileName) {
    return ($FileName -and (Test-Path -LiteralPath $FileName -PathType Leaf) -and
            (Get-FileHash -LiteralPath $FileName -Algorithm SHA256).Hash -eq $dllHash)
}
function Get-MenuCommand([string]$key) {
    $item = Get-Item -LiteralPath "$key\command" -ErrorAction SilentlyContinue
    if ($item) { return $item.GetValue('') }
    return ''
}
if (Get-Process -Name FrameCover -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $app }) {
    throw '请先关闭此位置正在运行的 FrameCover，再重试。'
}
if ($Uninstall) {
    if (-not (Test-Path -LiteralPath $marker) -or (Get-Content -LiteralPath $marker -First 1) -ne 'FrameCover-v1') {
        throw '未找到本安装程序创建的安装记录。'
    }
    if (Get-ChildItem -LiteralPath (Join-Path $base 'Recovery') -Filter '*.undo' -ErrorAction SilentlyContinue) {
        throw '有未完成的恢复记录，请先打开原视频完成恢复。'
    }
    foreach ($key in $keys) {
        if ((Get-MenuCommand $key) -eq $command) {
            Remove-Item -LiteralPath "$key\command" -Force
            if ((Get-Item -LiteralPath $key).SubKeyCount -eq 0) { Remove-Item -LiteralPath $key -Force }
        }
    }
    if ((Test-Path -LiteralPath $link) -and $ws.CreateShortcut($link).TargetPath -eq $app) {
        Remove-Item -LiteralPath $link -Force
    }
    foreach ($name in ($files + @('libmpv-2.dll','FrameCover.install','ffmpeg.exe','ffprobe.exe'))) {
        $owned = Join-Path $base $name
        if ($tools.ContainsKey($name) -and (Test-Path -LiteralPath $owned) -and (Get-FileHash -LiteralPath $owned).Hash -ne $tools[$name]) { continue }
        if (Test-Path -LiteralPath $owned -PathType Leaf) { Remove-Item -LiteralPath $owned -Force }
    }
    Write-Host '已移除程序。个人设置、其他文件和视频均保留。'
    return
}
if ($base -eq $PSScriptRoot) { throw '请从解压目录安装至另一个独立目录。' }
if ((Test-Path -LiteralPath $base) -and -not (Test-Path -LiteralPath $marker) -and
    (Get-ChildItem -LiteralPath $base -Force | Where-Object { $_.Name -notin 'window.txt','theme.txt','Recovery' } | Select-Object -First 1)) {
    throw '安装目录非空且没有安装记录，请选择空目录。'
}
if (-not (Test-Path -LiteralPath "$env:ProgramFiles\dotnet\shared\Microsoft.WindowsDesktop.App") -or
    -not (Get-ChildItem -LiteralPath "$env:ProgramFiles\dotnet\shared\Microsoft.WindowsDesktop.App" -Directory -Filter '10.0.*')) {
    throw '需要 .NET 10 Desktop Runtime x64。https://dotnet.microsoft.com/download/dotnet/10.0'
}
foreach ($name in $files) {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $name) -PathType Leaf)) { throw "安装包缺少 $name" }
}
if (-not $Portable) {
    foreach ($key in $keys) {
        if ((Get-MenuCommand $key) -and (Get-MenuCommand $key) -ne $command) { throw '已有其他位置的 FrameCover 右键菜单，请先卸载旧版。' }
    }
    if ((Test-Path -LiteralPath $link) -and $ws.CreateShortcut($link).TargetPath -ne $app) { throw '已有同名快捷方式，请先确认其来源。' }
}
$temp = $null
try {
    if ($LibMpv) {
        $LibMpv = (Resolve-Path -LiteralPath $LibMpv).Path
        if (-not (Test-Decoder $LibMpv)) { throw '解码库 SHA-256 不符，请核对版本。' }
    } else {
        foreach ($candidate in @($decoder,(Join-Path $PSScriptRoot 'libmpv-2.dll'),(Join-Path (Split-Path $base -Parent) 'mpv.net\libmpv-2.dll'))) {
            if (Test-Decoder $candidate) { $LibMpv = $candidate; break }
        }
    }
    if (-not $LibMpv) {
        $url = 'https://github.com/mpvnet-player/mpv.net/releases/download/v7.1.2.0/mpv.net-v7.1.2.0-portable-x64.zip'
        Write-Host "从 mpv.net 官方发布包提取解码库，约 109 MiB。下载地址 $url"
        if ((Read-Host '允许下载？输入 Y 继续') -ne 'Y') { throw '已取消。可将指定版本的 libmpv-2.dll 放在安装包旁离线安装。' }
        $temp = Join-Path ([IO.Path]::GetTempPath()) ('FrameCover-' + [guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory($temp)
        $zip = Join-Path $temp 'mpv.zip'
        $ProgressPreference = 'SilentlyContinue'
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $url -UseBasicParsing -OutFile $zip
        if ((Get-FileHash -LiteralPath $zip).Hash -ne '33CBA35BC6A8EBBB441A68CB9F3D26C366A2457F6A969CE50B95B0E7DD163431') { throw '上游压缩包校验失败。' }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        $LibMpv = Join-Path $temp 'libmpv-2.dll'
        try { [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('libmpv-2.dll'),$LibMpv) }
        finally { $archive.Dispose() }
        if (-not (Test-Decoder $LibMpv)) { throw '解码库校验失败。' }
    }
    if ($FFmpegDirectory) {
        $FFmpegDirectory = (Resolve-Path -LiteralPath $FFmpegDirectory).Path
        if (-not (Test-FrameCoverTools $FFmpegDirectory)) { throw '请提供指定版本的 ffmpeg.exe 和 ffprobe.exe。' }
    } else {
        foreach ($folder in $base,$PSScriptRoot) {
            if (Test-FrameCoverTools $folder) { $FFmpegDirectory = $folder; break }
        }
    }
    if (-not $FFmpegDirectory) {
        $url = 'https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip'
        Write-Host "分片 MP4 和 TS 转封装需要 FFmpeg 和 FFprobe，下载约 114 MiB。$url"
        if ((Read-Host '允许下载？输入 Y 继续') -ne 'Y') { throw '已取消。也可将指定版本的两个程序放在安装包旁离线安装。' }
        if (-not $temp) {
            $temp = Join-Path ([IO.Path]::GetTempPath()) ('FrameCover-' + [guid]::NewGuid().ToString('N'))
            [void][IO.Directory]::CreateDirectory($temp)
        }
        $zip = Join-Path $temp 'ffmpeg.zip'
        $ProgressPreference = 'SilentlyContinue'
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $url -UseBasicParsing -OutFile $zip
        if ((Get-FileHash -LiteralPath $zip).Hash -ne 'B9BBBB3ACECE000CBEEC994F856649354E52C773807841E78908374B24D658FD') { throw 'FFmpeg 压缩包校验失败。' }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try {
            foreach ($name in $tools.Keys) {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry("ffmpeg-9.1-essentials_build/bin/$name"),(Join-Path $temp $name))
            }
        } finally { $archive.Dispose() }
        if (-not (Test-FrameCoverTools $temp)) { throw '转封装组件校验失败。' }
        $FFmpegDirectory = $temp
    }
    foreach ($name in $tools.Keys) {
        $existing = Join-Path $base $name
        if ((Test-Path -LiteralPath $existing) -and (Get-FileHash -LiteralPath $existing).Hash -ne $tools[$name]) {
            throw "目标目录中已有不同版本的 $name，未覆盖。"
        }
    }
    [void][IO.Directory]::CreateDirectory($base)
    Set-Content -LiteralPath $marker -Value 'FrameCover-v1' -Encoding ASCII
    if ($LibMpv -ne $decoder) { Copy-Item -LiteralPath $LibMpv -Destination $decoder -Force }
    if ($FFmpegDirectory -ne $base) {
        foreach ($name in $tools.Keys) { Copy-Item -LiteralPath (Join-Path $FFmpegDirectory $name) -Destination $base -Force }
    }
    foreach ($name in $files) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $base -Force }
    if (-not $Portable) {
        foreach ($key in $keys) {
            [void](New-Item -Path $key -Force)
            [void](New-Item -Path "$key\command" -Force)
            $verb = if ($key.Contains('\.ts\')) { 'TS 视频转 MP4 并设置封面' } else { '设置视频封面' }
            Set-Item -LiteralPath $key -Value $verb
            Set-ItemProperty -LiteralPath $key -Name MUIVerb -Value $verb
            Set-ItemProperty -LiteralPath $key -Name Icon -Value "$app,0"
            Set-ItemProperty -LiteralPath $key -Name MultiSelectModel -Value 'Single'
            Set-Item -LiteralPath "$key\command" -Value $command
        }
        $shortcut = $ws.CreateShortcut($link)
        $shortcut.TargetPath = $app
        $shortcut.WorkingDirectory = $base
        $shortcut.Save()
    }
    Write-Host "FrameCover 安装完成  $app"
} finally {
    if ($temp) {
        foreach ($name in 'libmpv-2.dll','mpv.zip','ffmpeg.zip','ffmpeg.exe','ffprobe.exe') {
            $known = Join-Path $temp $name
            if (Test-Path -LiteralPath $known -PathType Leaf) { Remove-Item -LiteralPath $known -Force }
        }
        if (-not (Get-ChildItem -LiteralPath $temp -Force)) { [IO.Directory]::Delete($temp) }
    }
}
