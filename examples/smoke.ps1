# Run from the extracted Windows build. Never opens or mutates your normal inventory.
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot '..\violet.exe'
$gui = Join-Path $PSScriptRoot '..\VioletDesktop.exe'
$previous = $env:VIOLET_HOME
$env:VIOLET_HOME = Join-Path ([IO.Path]::GetTempPath()) ('violet-smoke-' + [guid]::NewGuid().ToString('N'))
function Invoke-Violet {
    $out = & $exe @args
    if ($LASTEXITCODE -ne 0) { throw "Violet failed on $args" }
    return ($out | ConvertFrom-Json)
}
try {
    $check = Start-Process -FilePath $gui -ArgumentList '--ui-check' -WindowStyle Hidden -PassThru
    if (-not $check.WaitForExit(15000) -or $check.ExitCode -ne 0) { throw 'Native UI check failed' }
    $null = Invoke-Violet instance_create --kind linux --name build --installed-gib 9
    $null = Invoke-Violet instance_create --kind linux --name test --installed-gib 8
    $null = Invoke-Violet volume_create --kind shared --volume assets --size-gib 500
    foreach ($n in 'build','test') { $null = Invoke-Violet volume_attach --name $n --volume assets }
    $null = Invoke-Violet instance_configure --name build --cpu 4 --memory-mib 4096
    $check = Start-Process -FilePath $gui -ArgumentList '--window-check' -WindowStyle Hidden -PassThru
    if (-not $check.WaitForExit(20000) -or $check.ExitCode -ne 0) { throw 'Desktop render and navigation failed' }
    $state = Invoke-Violet inventory
    if ($state.instances.build.cpu -ne 4 -or $state.instances.build.memory_mib -ne 4096) { throw 'Stopped instance configuration failed' }
    if ($state.volumes.'build-os'.size_gib -ne 14 -or $state.volumes.assets.attachments.build -ne 'ro' -or $state.volumes.assets.attachments.test -ne 'ro') {throw 'Storage invariant failed'}
    $state | ConvertTo-Json -Depth 8
    if ($state.host.whp) {
        $probe = Invoke-Violet host_probe
        if ($probe.ax -ne '0x5649') {throw 'vCPU signature failed'}
        $probe
    }
    foreach ($n in 'build','test') {$null = Invoke-Violet instance_remove --name $n --confirm $n}
    $null = Invoke-Violet volume_remove --volume assets --confirm assets
    'Native UI and storage smoke checks passed.'
} finally {
    "Scratch metadata: $env:VIOLET_HOME"
    $env:VIOLET_HOME = $previous
}
