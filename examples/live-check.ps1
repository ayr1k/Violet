# Opt-in hardware test for the prepared Alpine profile. Never writes to its disks.
param([string]$Instance='alpine')
$ErrorActionPreference='Stop'
$exe=Join-Path $PSScriptRoot '..\violet.exe'
$old=$env:VIOLET_EXEC
try {
    $env:VIOLET_EXEC=$Instance
    $argsObject=@{name=$Instance;command='cat /etc/alpine-release; uname -m; test -b /dev/vda || exit 4; exit 7'}
    $request=@{jsonrpc='2.0';method='tools/call';id=1;params=@{name='guest_run';arguments=$argsObject}}
    $result=($request | ConvertTo-Json -Depth 8 -Compress | & $exe mcp | ConvertFrom-Json).result
    if (!$result -or $result.isError) {throw "MCP call failed. $($result.content[0].text)"}
    $data=$result.structuredContent
    if ($data.code -ne 7 -or !$data.shutdown -or $data.network -or $data.output -notmatch 'x86_64') {throw "Unexpected response: $data"}
    $data
    'Alpine boot, CPU architecture, system disk, expected exit code 7 and shutdown passed.'
} finally { $env:VIOLET_EXEC=$old }
