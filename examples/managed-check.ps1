# Isolated opt-in offline test. Starts two WHPX guests, using a fresh profile.
param([string]$Iso)
$ErrorActionPreference='Stop'
$bin=Join-Path $PSScriptRoot '..\violet.exe'
if(!$Iso){$Iso=Join-Path $PSScriptRoot '..\data\images\alpine-virt-3.25.0-x86_64.iso'}
if((Get-FileHash -LiteralPath $Iso).Hash -ne '185c413aa9120a3a44caa6a63f8591fd4780f20a551fd3f9a7c96851f3c83360'){throw 'Unexpected Alpine image'}
$oldHome=$env:VIOLET_HOME
$oldExec=$env:VIOLET_EXEC
$root=Join-Path ([IO.Path]::GetTempPath()) ('violet-managed-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $root
function VM {
    $reply=& $bin @args
    if($LASTEXITCODE){throw "Violet failed: $args"}
    $reply|ConvertFrom-Json
}
function Stop-Guest($n){
    if(!(VM inventory).instances.$n.run){return}
    $null=VM instance_stop --name $n
    for($j=0;$j -lt 30;$j++){
        Start-Sleep -Seconds 1
        if(!(VM inventory).instances.$n.run){return}
    }
    throw "Shutdown failed on $n"
}
try{
    $env:VIOLET_HOME=$root
    $env:VIOLET_EXEC='build,read'
    $null=VM inventory
    $img=Join-Path $root 'images\alpine-virt.iso'
    [IO.File]::Copy((Resolve-Path -LiteralPath $Iso).Path,$img,$false)
    $null=VM instance_create --name build --kind linux --profile alpine --iso alpine-virt.iso --installed-gib 2 --memory-mib 1024
    $null=VM volume_create --volume assets --kind shared --size-gib 1 --ext4-iso alpine-virt.iso
    $null=VM volume_attach --name build --volume assets --mode rw
    $before=VM guest_run --name build --command 'set -e; echo durable >/mnt/violet/assets/proof; df -k /mnt/violet/assets |tail -1'
    if($before.code -ne 0){throw 'Initial mount failed'}
    $growth=VM volume_grow --volume assets --size-gib 3
    if(!$growth.resize_on_boot){throw 'Missing growth hint'}
    $after=VM guest_run --name build --command 'set -e; grep -qx durable /mnt/violet/assets/proof; df -k /mnt/violet/assets |tail -1'
    if($after.code -ne 0 -or [int](($after.output.Trim() -split '\s+')[1]) -le [int](($before.output.Trim() -split '\s+')[1])){throw 'Volume did not grow'}
    "ext4: $($before.output.Trim()) -> $($after.output.Trim())"
    $null=VM volume_detach --name build --volume assets
    $b=VM backup_create --name build
    if((VM backup_verify --file $b.file).sha256 -ne $b.sha256){throw 'Backup digest mismatch'}
    $null=VM backup_restore --file $b.file --target read
    $vol=VM backup_create --volume assets
    $null=VM backup_restore --file $vol.file --target replica
    if(!(VM inventory).volumes.replica.ext4){throw 'Lost ext4 metadata'}
    foreach($n in 'build','read'){
        $null=VM volume_attach --name $n --volume assets --mode ro
        $null=VM instance_start --name $n --display embedded
    }
    foreach($n in 'build','read'){
        $null=VM guest_wait --name $n --timeout 45
        $r=VM guest_exec --name $n --command 'set -e; grep -qx durable /mnt/violet/assets/proof; grep /mnt/violet/assets /proc/mounts; if touch /mnt/violet/assets/bad; then exit 1; fi; exit 7'
        if($r.code -ne 7 -or $r.stdout -notmatch 'ext4 ro,'){throw 'Shared access failed'}
        "$n $($r.stdout.Trim())"
    }
    [IO.File]::WriteAllBytes((Join-Path $root 'inbox\data.bin'),[byte[]](0..255)*8192)
    $sent=VM guest_push --name build --file data.bin --filename 'sample data.bin'
    if((VM guest_files --name build).paths -notcontains $sent.guest_path){throw 'Guest list mismatch'}
    $out=VM guest_pull --name build --guest-path $sent.guest_path
    if($out.bytes -ne 2097152 -or $sent.sha256 -ne (Get-FileHash -LiteralPath $out.path).Hash){throw 'Transfer mismatch'}
    "Live guest 2 MiB SHA-256 $($out.sha256)"
    foreach($n in 'build','read'){Stop-Guest $n}
    foreach($n in 'build','read'){$null=VM instance_remove --name $n --confirm $n}
    foreach($n in 'assets','replica'){$null=VM volume_remove --volume $n --confirm $n}
    foreach($f in $b.file,$vol.file){Remove-Item -LiteralPath (Join-Path $root "backups\$f")}
    Remove-Item -LiteralPath $img
    'Managed Alpine, dual readers, live shell, transfer and backup passed.'
}finally{
    foreach($n in 'build','read'){try{Stop-Guest $n}catch{Write-Warning $_}}
    $env:VIOLET_HOME=$oldHome
    $env:VIOLET_EXEC=$oldExec
    "Scratch logs: $root"
}
