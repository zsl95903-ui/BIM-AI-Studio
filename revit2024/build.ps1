[CmdletBinding()]
param([string]$RevitDir='C:\Program Files\Autodesk\Revit 2024')
$ErrorActionPreference='Stop'
$base=Join-Path $PSScriptRoot 'artifacts'
$out=Join-Path $base 'package'
function Build-Component([string]$project,[string]$folder) {
    $file=Join-Path $PSScriptRoot $project
    $obj=Join-Path $base ('obj\'+[IO.Path]::GetFileNameWithoutExtension($file)+'\')
    dotnet build $file -c Release -o $folder "-p:BaseIntermediateOutputPath=$obj" "-p:RevitDir=$RevitDir" "-p:ProductDll=$out\BimBatch2024.dll" "-p:PathMap=$PSScriptRoot=/_/revit2024" -p:DebugType=None -p:DebugSymbols=false -v:q
    if ($LASTEXITCODE -ne 0) { throw "Build failed $project" }
}
Build-Component 'BimBatch2024.csproj' $out
Build-Component 'BimBatch2024.Attachments.csproj' "$out\AttachmentWorker"
Build-Component 'runtime2024\BimBatch2024.Reference.csproj' "$out\ReferenceRuntime"
Build-Component 'BimBatch2024.Tests.csproj' "$base\tests"
foreach ($name in 'Read-DrawingRegion.ps1','DrawingIndex.cjs','V31.md','MCP-1.1.md','New-McpConfig.ps1','Install.ps1','Connect-ChineseLibrary.ps1','CHINESE-LIBRARY.md','Invoke-Agent.ps1','Ask-RevitAgent.ps1','Revit2024.Mcp.cjs','README.md','AGENT-BRIDGE.md','AGENT-DIALOGUE.md','THIRD-PARTY-NOTICES.md','sample.csv','native-example.json') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $out -Force
}
node --test "$PSScriptRoot\Revit2024.Mcp.test.cjs" "$PSScriptRoot\DrawingIndex.test.cjs"
if ($LASTEXITCODE -ne 0) { throw 'MCP regression failed' }
Write-Output "Package ready at $out"
