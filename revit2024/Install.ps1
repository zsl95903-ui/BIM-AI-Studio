[CmdletBinding()]
param([string]$LibraryRoot, [switch]$StageForNextStart)

$ErrorActionPreference = 'Stop'
$defaultExe = 'C:\Program Files\Autodesk\Revit 2024\Revit.exe'
if (-not (Test-Path -LiteralPath $defaultExe)) {
    $registrations = Get-ChildItem 'HKLM:\SOFTWARE\Autodesk\Revit\2024' -ErrorAction SilentlyContinue
    if (-not ($registrations | Where-Object PSChildName -Like 'REVIT-*')) {
        throw '未找到 Revit 2024。'
    }
}
$running = Get-Process Revit -ErrorAction SilentlyContinue | Where-Object { $_.Path -match 'Revit 2024[\\/]Revit\.exe$' }
if ($running -and -not $StageForNextStart) {
    throw '请退出 Revit 2024 后再部署插件。'
}
$assembly = Join-Path $PSScriptRoot 'BimBatch2024.dll'
if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) { throw '安装目录缺少 BimBatch2024.dll。' }
if ($LibraryRoot) {
    $LibraryRoot = (Resolve-Path -LiteralPath $LibraryRoot).ProviderPath
    if (-not (Test-Path -LiteralPath $LibraryRoot -PathType Container)) { throw '族库路径必须是目录。' }
}
$local = Join-Path $env:LOCALAPPDATA 'BimBatch2024'
$addinDir = Join-Path $env:APPDATA 'Autodesk/Revit/Addins/2024'
$worker = Join-Path $PSScriptRoot "AttachmentWorker"
$workerExe = Join-Path $worker "BimBatch2024.Attachments.exe"
if (-not (Test-Path -LiteralPath $workerExe -PathType Leaf)) { throw "安装包缺少图纸解析组件。" }
$reference = Join-Path $PSScriptRoot 'ReferenceRuntime'
if (-not (Test-Path -LiteralPath (Join-Path $reference 'BimBatch2024.Reference.dll') -PathType Leaf)) {
    throw '安装包缺少 2027 参考工具运行时。'
}
$mainHash = (Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash.Substring(0, 10)
$engineHash = (Get-FileHash -LiteralPath (Join-Path $reference 'BimBatch2024.Reference.dll') -Algorithm SHA256).Hash.Substring(0, 10)
$runtime = Join-Path $local "ref-$mainHash-$engineHash"
$dest = Join-Path $runtime 'BimBatch2024.dll'
$referenceDest = Join-Path $runtime 'ReferenceRuntime'
$workerDest = Join-Path $runtime 'AttachmentWorker'
New-Item -ItemType Directory -Force -Path $runtime, $addinDir, $referenceDest | Out-Null
New-Item -ItemType Directory -Force -Path $workerDest | Out-Null
foreach ($group in @(
    @{ Source = @(Get-Item -LiteralPath $assembly) + @(foreach ($entry in 'Revit2024.Mcp.cjs','DrawingIndex.cjs','New-McpConfig.ps1','Read-DrawingRegion.ps1','V31.md') { Get-Item -LiteralPath (Join-Path $PSScriptRoot $entry) }); Destination = $runtime },
    @{ Source = @(Get-ChildItem -LiteralPath $reference -File -Filter '*.dll'); Destination = $referenceDest },
    @{ Source = @(Get-ChildItem -LiteralPath $worker -File); Destination = $workerDest }
)) {
    foreach ($file in $group.Source) {
        $target = Join-Path $group.Destination $file.Name
        if ((Test-Path -LiteralPath $target -PathType Leaf) -and
            (Get-FileHash -LiteralPath $target).Hash -eq (Get-FileHash -LiteralPath $file.FullName).Hash) { continue }
        Copy-Item -LiteralPath $file.FullName -Destination $target -Force
    }
}
if ($LibraryRoot) {
    Set-Content -LiteralPath (Join-Path $local 'family-root.txt') -Value $LibraryRoot -Encoding UTF8
}
$path = [System.Security.SecurityElement]::Escape($dest)
$manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>BIM 批量建模 2024</Name>
    <Assembly>$path</Assembly>
    <AddInId>EB708BAC-A761-442E-9A0B-4B20CE8FF50D</AddInId>
    <FullClassName>BimBatch2024.Application</FullClassName>
    <VendorId>BIBA</VendorId>
    <VendorDescription>BIM Batch for Autodesk Revit 2024</VendorDescription>
  </AddIn>
</RevitAddIns>
"@
$manifestPath = Join-Path $addinDir 'BimBatch2024.addin'
$next = "$manifestPath.next"
Set-Content -LiteralPath $next -Value $manifest -Encoding UTF8
if (Test-Path -LiteralPath $manifestPath) {
    [IO.File]::Replace($next, $manifestPath, "$manifestPath.previous")
} else {
    [IO.File]::Move($next, $manifestPath)
}
Write-Host '已注册 Revit 2024 插件。附加模块 → BIM Studio · 2024 → 外部协作。内嵌建模默认收起。'
