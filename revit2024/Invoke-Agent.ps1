[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$RevitProcessId,
    [Parameter(Mandatory)][string]$Json
)
$ErrorActionPreference = 'Stop'
$pipe = [IO.Pipes.NamedPipeClientStream]::new('.', "BimBatch2024.$RevitProcessId", [IO.Pipes.PipeDirection]::InOut)
try {
    $pipe.Connect(8000)
    $utf8 = [Text.UTF8Encoding]::new($false)
    $writer = [IO.StreamWriter]::new($pipe, $utf8, 4096, $true)
    $reader = [IO.StreamReader]::new($pipe, $utf8, $false, 4096, $true)
    try {
        $writer.AutoFlush = $true
        $writer.WriteLine(($Json | ConvertFrom-Json | ConvertTo-Json -Depth 20 -Compress))
        $result = $reader.ReadLine()
        if (-not $result) { throw '插件没有返回响应。' }
        $result
    } finally {
        $reader.Dispose()
        $writer.Dispose()
    }
} finally {
    $pipe.Dispose()
}
