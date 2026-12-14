[CmdletBinding()]
param([Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$RevitProcessId)
$ErrorActionPreference='Stop'
$process=Get-Process -Id $RevitProcessId
if ($process.ProcessName -ne 'Revit'){throw 'PID does not belong to Revit.'}
$node=(Get-Command node.exe -CommandType Application|Select-Object -First 1).Source
$entry=(Resolve-Path (Join-Path $PSScriptRoot 'Revit2024.Mcp.cjs')).Path
@{mcpServers=@{'revit-2024'=@{command=$node;args=@($entry,'--pid',"$RevitProcessId")}}}|ConvertTo-Json -Depth 6
