# Opt-in: boots a disposable trusted Alpine clone with NAT and one loopback port.
param([Parameter(Mandatory=$true)][string]$Checkpoint)
$ErrorActionPreference='Stop'
$bin=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\violet.exe')).Path
function VM {
    $raw=& $bin @args
    if($LASTEXITCODE){throw "Violet operation failed: $($args[0])"}
    $raw|ConvertFrom-Json
}
$token='net-'+[Guid]::NewGuid().ToString('N')
$old=$env:VIOLET_EXEC
$disk=$null
$owned=$null
try {
    $env:VIOLET_EXEC=$token
    $disk=(VM checkpoint_restore --checkpoint $Checkpoint --target $token).disk_id
    $profile=(VM inventory).instances.$token
    if(!$profile.alpine -or $profile.nat -or $profile.forwards){throw 'Expected offline managed Alpine'}
    $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    try{$listener.Start();$port=$listener.LocalEndpoint.Port}finally{$listener.Stop()}
    $null=VM linux_network --name $token --network nat --forwards ($port.ToString()+':8080')
    $plan=VM instance_plan --name $token
    if(!(($plan.args -join ' ').Contains("hostfwd=tcp:127.0.0.1:$port-:8080"))){throw 'Bad forwarding plan'}
    $owned=(VM instance_start --name $token --display headless --if-disk-id $disk).launched
    $null=VM guest_wait --name $token --timeout 50
    $reply=VM guest_exec --name $token --command 'ip route; (printf "HTTP/1.1 200 OK\r\nContent-Length: 13\r\nConnection: close\r\n\r\nviolet-net-ok" | nc -l -p 8080 -w 5) >/dev/null 2>&1 </dev/null &'
    if($reply.code -or $reply.stdout -notmatch 'default via'){throw 'Missing guest route'}
    Start-Sleep -Milliseconds 300
    $c=[Net.WebClient]::new()
    try{$c.Proxy=$null;$body=$c.DownloadString("http://127.0.0.1:$port/")}finally{$c.Dispose()}
    if($body -ne 'violet-net-ok'){throw 'Loopback response mismatch'}
    "Loopback HTTP passed, host 127.0.0.1:$port to guest 8080."
}finally{
    try{
        if($owned){
            $null=VM instance_stop --name $token --if-birth $owned.born
            for($j=0;$j -lt 45 -and (VM inventory).instances.$token.run;$j++){Start-Sleep -Seconds 1}
        }
        if($disk){
            $null=VM instance_remove --name $token --confirm $token --if-disk-id $disk
            'Disposable disk removed.'
        }
    }finally{$env:VIOLET_EXEC=$old}
}
