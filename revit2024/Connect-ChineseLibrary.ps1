#requires -Version 7.0
[CmdletBinding(SupportsShouldProcess)]
param([string]$LibraryRoot, [switch]$Apply)
$ErrorActionPreference = 'Stop'
$official = 'https://www.autodesk.com/support/technical/article/caas/tsarticles/ts/2BQRb68xV4vUxhiNWfnv7k.html'
$homeDir = Join-Path $env:LOCALAPPDATA 'BimBatch2024'
$config = Join-Path $homeDir 'family-root.txt'
$base = [Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\SOFTWARE\Autodesk\Revit\2024\RCL','RVT_S_CONTENTPATH',$null)
if (!$base) { $base = Join-Path $env:ProgramData 'Autodesk\RVT 2024' }
$default = Join-Path ([Environment]::ExpandEnvironmentVariables($base)) 'Libraries\Chinese'
$custom = if (Test-Path -LiteralPath $config) { [IO.File]::ReadAllText($config).Trim() }
$override = $env:BIMBATCH2024_LIBRARY_ROOT
$active = @($override,$custom,$default) | Where-Object { $_ } | Select-Object -First 1
$dirs = if ($LibraryRoot) { (Resolve-Path -LiteralPath $LibraryRoot).ProviderPath } else {
    @($override,$custom,$default,(Join-Path $homeDir 'Chinese')) | Where-Object { $_ } | Select-Object -Unique
}
$seen = @{}
$rows = foreach ($dir in $dirs) {
    if (!(Test-Path -LiteralPath $dir -PathType Container)) { continue }
    $path = (Get-Item -LiteralPath $dir).FullName
    if ($seen.ContainsKey($path)) { continue }
    $seen[$path] = $true
    $count = (Get-ChildItem -LiteralPath $path -Filter '*.rfa' -File -Recurse | Measure-Object).Count
    [pscustomobject]@{ RFA=$count; Active=($path -eq $active.TrimEnd('\','/')); Path=$path }
}
$rows | Sort-Object RFA -Descending
Write-Host "Autodesk Chinese Content v1 for Revit 2024 (RVTCPCHS.exe) $official"
if (!$rows -or !(($rows | Measure-Object RFA -Sum).Sum)) {
    throw '未发现 RFA。请安装官方中文内容包，或用 -LibraryRoot 指定现有族库。'
}
if (!$Apply) { return }
if (!$LibraryRoot) { throw '请用 -LibraryRoot 明确指定要启用的目录。' }
if ($override) { throw 'BIMBATCH2024_LIBRARY_ROOT 优先于配置文件，请先核对环境变量。' }
$selected = @($rows)[0].Path
if ($PSCmdlet.ShouldProcess($selected,'设置 Revit 2024 插件的族库目录')) {
    [void][IO.Directory]::CreateDirectory($homeDir)
    $temp = Join-Path $homeDir ([IO.Path]::GetRandomFileName())
    [IO.File]::WriteAllText($temp,$selected)
    if (Test-Path -LiteralPath $config) {
        [IO.File]::Replace($temp,$config,"$config.$([Guid]::NewGuid().ToString('N')).bak")
    } else { [IO.File]::Move($temp,$config) }
    Write-Host '已设置。重新启动 Revit 2024 后在插件工具页重建索引。'
}
