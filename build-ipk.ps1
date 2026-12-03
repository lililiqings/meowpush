# ============================================================
#  构建 luci-app-meowpush 的 ipk（不依赖 OpenWrt buildroot / git / 第三方 tar）
#  用 .NET 的 System.Formats.Tar 写内层 tar，能正确写 Unix 权限位
#  （Windows 自带的 tar 不支持 --mode）
#
#  用法：
#    pwsh -File .\build-ipk.ps1                 # 产物进 dist/
#    pwsh -File .\build-ipk.ps1 -OutDir D:\out  # 换输出目录
#    pwsh -File .\build-ipk.ps1 -SkipPublish    # 用已有的 publish 产物，不重新编译
# ============================================================
param(
    [string]$OutDir = (Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'dist'),
    [string]$Version = '1.0.0',
    [string]$Release = '1',
    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Formats.Tar

$repo   = Split-Path -Parent $MyInvocation.MyCommand.Path
$pkgDir = Join-Path $repo 'luci-app-meowpush'
$build  = Join-Path $pkgDir 'root/usr/share/meowpush/build'
$publish = Join-Path $build 'publish'

# ---------- 0. 先编服务端，产物进 ipk 的构建上下文 ----------
if (-not $SkipPublish) {
    $proj = Join-Path $repo 'server/MeowPushServer'
    if (-not (Test-Path $proj)) { throw "找不到服务端工程：$proj" }
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
    Push-Location $proj
    try {
        & dotnet publish -c Release -o $publish | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败" }
    } finally {
        Pop-Location
    }
    # 容器里不需要 IIS 配置文件
    $wc = Join-Path $publish 'web.config'
    if (Test-Path $wc) { Remove-Item $wc -Force }
}

if (-not (Test-Path (Join-Path $publish 'MeowPushServer.dll'))) {
    throw "缺少 publish/MeowPushServer.dll，先跑一次不带 -SkipPublish 的构建"
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$arch = 'all'
$name = "luci-app-meowpush_${Version}-${Release}_${arch}.ipk"

function New-GzTar {
    param([string]$OutFile, [array]$Entries)
    if (Test-Path $OutFile) { Remove-Item $OutFile -Force }
    $fs = [IO.File]::Create($OutFile)
    $gz = [IO.Compression.GZipStream]::new($fs, [IO.Compression.CompressionLevel]::Optimal)
    $w  = [System.Formats.Tar.TarWriter]::new($gz, $false)
    try {
        foreach ($e in $Entries) {
            # 目录项必须显式写进包：opkg 不会替你创建缺失的父目录
            $type = if ($e.ContainsKey('Dir')) { [System.Formats.Tar.TarEntryType]::Directory } else { [System.Formats.Tar.TarEntryType]::RegularFile }
            $entry = [System.Formats.Tar.GnuTarEntry]::new($type, $e.Name)
            if ($e.ContainsKey('Dir')) {
                # 目录项不设 DataStream（.NET 会直接抛异常）
            } elseif ($e.ContainsKey('Text')) {
                $text = $e.Text
                if (-not $text.EndsWith("`n")) { $text += "`n" }
                $bytes = [Text.Encoding]::UTF8.GetBytes($text)
                $entry.DataStream = [IO.MemoryStream]::new($bytes)
            } else {
                $bytes = [IO.File]::ReadAllBytes($e.Path)
                $entry.DataStream = [IO.MemoryStream]::new($bytes)
            }
            $entry.Mode = [System.IO.UnixFileMode]$e.Mode
            $entry.Uid = 0
            $entry.Gid = 0
            $entry.UserName = 'root'
            $entry.GroupName = 'root'
            $entry.ModificationTime = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $w.WriteEntry($entry)
        }
    } finally {
        $w.Dispose(); $gz.Dispose(); $fs.Dispose()
    }
}

$stage = Join-Path $env:TEMP ("mpk-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $stage | Out-Null

try {
    # ---------- control ----------
    $control = @"
Package: luci-app-meowpush
Version: $Version-$Release
Depends: libc, luci-base, docker
Source: https://github.com/lililiqings/meowpush
SourceName: luci-app-meowpush
License: MIT
Section: luci
Category: LuCI
Subcategory: Services
Title: MeoW Push Service
Maintainer: lililiqings
Architecture: $arch
Installed-Size: 0
Description: MeoW 推送服务：iStoreOS 接到来电/事件后，经 MeowPush 推到手机通知栏，手机端装官方 App 即可。
"@

    $conffiles = "/etc/config/meowpush`n"

    $postinst = @"
#!/bin/sh
[ -n "`$`${IPKG_INSTROOT}" ] && exit 0
mkdir -p /etc/meowpush/configs
chmod 700 /etc/meowpush /etc/meowpush/configs 2>/dev/null
chmod 600 /etc/config/meowpush 2>/dev/null
chmod 600 /etc/meowpush/configs/keys.txt 2>/dev/null
chmod 755 /etc/init.d/meowpush /usr/libexec/meowpush-run /usr/bin/meowpush-push 2>/dev/null
/etc/init.d/meowpush enable >/dev/null 2>&1
/etc/init.d/meowpush restart >/dev/null 2>&1
exit 0
"@

    $prerm = @"
#!/bin/sh
[ -n "`$`${IPKG_INSTROOT}" ] && exit 0
/etc/init.d/meowpush stop >/dev/null 2>&1
/etc/init.d/meowpush disable >/dev/null 2>&1
exit 0
"@

    $ctlEntries = @(
        @{ Name = './control';  Text = $control;               Mode = 0x1A4 }  # 644
        @{ Name = './conffiles'; Text = $conffiles;            Mode = 0x1A4 }
        @{ Name = './postinst'; Text = ($postinst -replace "`r`n", "`n"); Mode = 0x1ED }  # 755
        @{ Name = './prerm';    Text = ($prerm    -replace "`r`n", "`n"); Mode = 0x1ED }
    )
    $ctlTar = Join-Path $stage 'control.tar.gz'
    New-GzTar -OutFile $ctlTar -Entries $ctlEntries

    # ---------- data ----------
    $root = Join-Path $pkgDir 'root'
    $dataEntries = New-Object System.Collections.Generic.List[object]

    # 先写目录项（自顶向下，保证父目录先出现）
    Get-ChildItem $root -Recurse -Directory | Sort-Object FullName | ForEach-Object {
        $relDir = $_.FullName.Substring($root.Length + 1).Replace('\', '/')
        $dataEntries.Add(@{ Name = "./$relDir/"; Dir = $true; Mode = 0x1ED })
    }

    # 需要可执行位的三个脚本（按相对路径判断，别用文件名，否则 /etc/config/meowpush 也会变成 755）
    $execPaths = @('etc/init.d/meowpush', 'usr/bin/meowpush-push', 'usr/libexec/meowpush-run')
    Get-ChildItem $root -Recurse -File | Where-Object { $_.Name -notin @('web.config') -and $_.Extension -ne '.pdb' } | ForEach-Object {
        $relPath = $_.FullName.Substring($root.Length + 1).Replace('\', '/')
        $rel = './' + $relPath
        $isExec = $execPaths -contains $relPath
        $dataEntries.Add(@{ Name = $rel; Path = $_.FullName; Mode = $(if ($isExec) { 0x1ED } else { 0x1A4 }) })
    }

    $dataTar = Join-Path $stage 'data.tar.gz'
    New-GzTar -OutFile $dataTar -Entries $dataEntries

    # ---------- outer ----------
    # 外层用系统 bsdtar，opkg 的解析器读 .NET 写的 tar 头会报 "truncating field" 告警
    $ipk = Join-Path $OutDir $name
    [IO.File]::WriteAllText((Join-Path $stage 'debian-binary'), "2.0`n", (New-Object System.Text.UTF8Encoding($false)))
    if (Test-Path $ipk) { Remove-Item $ipk -Force }
    & 'C:\Windows\System32\tar.exe' -czf $ipk -C $stage debian-binary control.tar.gz data.tar.gz
    if ($LASTEXITCODE -ne 0) { throw "外层 tar 打包失败" }

    "built: $ipk ($((Get-Item $ipk).Length) bytes)"
} finally {
    Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
}
