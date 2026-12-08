# Boot a fresh offline system and check durable storage and shared read-only attachments.
param([string]$Iso)
$ErrorActionPreference='Stop'
$bin=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\violet.exe')).Path
if (!$Iso) {$Iso=Join-Path $PSScriptRoot '..\data\images\alpine-virt-3.25.0-x86_64.iso'}
if ((Get-FileHash -LiteralPath $Iso).Hash -ne '185c413aa9120a3a44caa6a63f8591fd4780f20a551fd3f9a7c96851f3c83360'){throw 'Expected Alpine virt 3.25.0 x64 ISO'}
$root=Join-Path ([IO.Path]::GetTempPath()) ('violet-alpine-test-'+[Guid]::NewGuid().ToString('N'))
$oldHome=$env:VIOLET_HOME
$oldExec=$env:VIOLET_EXEC
$null=New-Item -ItemType Directory -Path $root
function Invoke-VM {
    $response=& $bin @args
    if($LASTEXITCODE){throw "Call failed: $args"}
    $response|ConvertFrom-Json
}
function Test-Job($name,$command){
    $r=Invoke-VM guest_run --name $name --command $command
    if($r.code -ne 0 -or !$r.shutdown -or $r.network){throw "$name failed: $($r.output)"}
    $r.output
}
try{
    $env:VIOLET_HOME=$root
    $env:VIOLET_EXEC='worker,reader'
    $null=Invoke-VM inventory
    [IO.File]::Copy((Resolve-Path -LiteralPath $Iso).Path,(Join-Path $root 'images\alpine-virt.iso'),$false)
    $null=Invoke-VM instance_create --kind linux --profile alpine --iso alpine-virt.iso --installed-gib 2 --memory-mib 1024 --name worker
    $payload=Join-Path $root 'inbox\input.bin'
    [IO.File]::WriteAllBytes($payload,[byte[]](0..255)*32)
    $artifact=Invoke-VM guest_run --name worker --file input.bin --command 'cat "$VIOLET_INPUT" > "$VIOLET_OUTPUT"; exit 3'
    if($artifact.code -ne 3 -or !$artifact.artifact.path -or (Get-FileHash -LiteralPath $artifact.artifact.path).Hash -ne (Get-FileHash -LiteralPath $payload).Hash){throw 'Job file mismatch'}
    "8 KiB artifact verified $($artifact.artifact.sha256)"
    $null=Invoke-VM volume_create --kind shared --size-gib 1 --volume scratch
    $null=Invoke-VM volume_attach --name worker --volume scratch --mode rw
    $before=Test-Job worker 'set -e; test "$(cat /sys/block/vdb/size)" = 2097152; test "$(cat /sys/block/vdb/ro)" = 0; test ! -e /dev/vdc; mkfs.ext4 -q /dev/vdb; mount /dev/vdb /mnt; echo violettest >/mnt/proof; umount /mnt; echo persistent >/root/proof; df -k / | tail -1'
    $null=Invoke-VM volume_detach --name worker --volume scratch
    $null=Invoke-VM checkpoint_create --name worker --target base
    $null=Invoke-VM checkpoint_restore --checkpoint base --target reader
    $null=Invoke-VM volume_grow --volume worker-os --size-gib 5
    foreach($n in 'worker','reader'){$null=Invoke-VM volume_attach --name $n --volume scratch --mode ro}
    $test='set -e; test "$(cat /sys/block/vdb/ro)" = 1; mount -o ro,noload /dev/vdb /mnt; grep -qx violettest /mnt/proof; grep -qx persistent /root/proof; umount /mnt; df -k / | tail -1'
    $after=Test-Job worker $test
    $restored=Test-Job reader $test
    $oldSize=[int](($before.Trim() -split '\s+')[1])
    if([int](($after.Trim() -split '\s+')[1]) -le $oldSize -or [int](($restored.Trim() -split '\s+')[1]) -ne $oldSize){throw 'Unexpected filesystem sizes'}
    "Worker: $before -> $after"
    "Restored: $restored"
    'Persistent root, automatic growth, checkpoint, one writer and two read-only attachments passed.'
    foreach($n in 'worker','reader'){$null=Invoke-VM instance_remove --name $n --confirm $n}
    $null=Invoke-VM checkpoint_remove --checkpoint base --confirm base
    $null=Invoke-VM volume_remove --volume scratch --confirm scratch
    Remove-Item -LiteralPath (Join-Path $root 'images\alpine-virt.iso')
}finally{
    "Scratch logs: $root"
    $env:VIOLET_HOME=$oldHome
    $env:VIOLET_EXEC=$oldExec
}
