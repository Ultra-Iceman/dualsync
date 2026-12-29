#Requires -Version 5.1
<#
    编译 DualSync.exe（单文件、无外部依赖、绿色）
    依赖：系统自带的 .NET Framework 4.x C# 编译器，无需安装任何 SDK
#>
[CmdletBinding()]
param(
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$cscCandidates = @(
    (Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
    (Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
)
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) { throw '找不到 .NET Framework 的 C# 编译器（csc.exe）' }

$out = Join-Path $root 'DualSync.exe'
$src = Join-Path $root 'src\DualSync.cs'
$ui = Join-Path $root 'src\ui.html'
$uiEn = Join-Path $root 'src\ui.en.html'
$verFile = Join-Path $root 'VERSION'

foreach ($f in @($src, $ui, $uiEn, $verFile)) { if (-not (Test-Path $f)) { throw "缺少源文件：$f" } }

# 版本号只有一个事实源：根目录的 VERSION 文件。编译成资源，运行时由 exe 自己读。
$version = (Get-Content $verFile -Raw -Encoding UTF8).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+') { throw "VERSION 格式不对：$version" }
if ($Clean -and (Test-Path $out)) { Remove-Item $out -Force }

$fw = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$args = @(
    '/nologo'
    '/target:winexe'
    '/optimize+'
    '/platform:anycpu'
    '/out:' + $out
    '/resource:' + $ui + ',ui.html'
    '/resource:' + $uiEn + ',ui.en.html'
    '/resource:' + $verFile + ',version.txt'
    ('/reference:' + (Join-Path $fw 'System.dll'))
    ('/reference:' + (Join-Path $fw 'System.Core.dll'))
    ('/reference:' + (Join-Path $fw 'System.Drawing.dll'))
    ('/reference:' + (Join-Path $fw 'System.Windows.Forms.dll'))
    $src
)

Write-Host '编译中…' -ForegroundColor Cyan
$output = & $csc @args 2>&1
$code = $LASTEXITCODE
if ($output) { $output | ForEach-Object { Write-Host $_ } }

if ($code -ne 0) { throw "编译失败，退出码 $code" }

$fi = Get-Item $out
Write-Host ''
Write-Host ('编译成功：{0}' -f $fi.FullName) -ForegroundColor Green
Write-Host ('  版本：{0}' -f $version)
Write-Host ('  大小：{0:N0} KB' -f ($fi.Length / 1KB))
Write-Host ('  时间：{0}' -f $fi.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'))
