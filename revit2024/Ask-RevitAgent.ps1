[CmdletBinding()]
param([Parameter(Mandatory)][int]$RevitProcessId,[Parameter(Mandatory)][string]$Question,[string]$PreviousJobId)
$ErrorActionPreference='Stop'
function Send-DialogueRequest([hashtable]$Request) {
    $Request.protocol='1.0'
    $reply=& "$PSScriptRoot/Invoke-Agent.ps1" -RevitProcessId $RevitProcessId -Json ($Request|ConvertTo-Json -Depth 6 -Compress)
    $result=$reply|ConvertFrom-Json
    if(!$result.ok){throw $result.error}
    $result
}
$hello=Send-DialogueRequest @{action='hello'}
if($hello.actions -notcontains 'agent_ask'){throw '当前进程尚未加载 2.3 版诊断接口。'}
$token=(Send-DialogueRequest @{action='context'}).context.document.documentToken
if(!$token){throw '当前没有打开项目。'}
$turn=[guid]::NewGuid().ToString('N')
$r=Send-DialogueRequest @{action='agent_ask';documentToken=$token;query=$Question;requestId=$turn;jobId=$PreviousJobId}
$timer=[Diagnostics.Stopwatch]::StartNew()
while($r.state -eq 'running'){
    Start-Sleep -Milliseconds 800
    if($timer.Elapsed.TotalSeconds -gt 130){
        Send-DialogueRequest @{action='agent_stop';documentToken=$token;jobId=$turn}|Out-Null
        throw '本轮超时，已请求停止。'
    }
    $r=Send-DialogueRequest @{action='agent_poll';documentToken=$token;jobId=$turn}
}
if($r.state -ne 'completed'){throw $r.error}
$r|Select-Object jobId,answer,trace,readOnly
