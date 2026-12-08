# Opt-in offline WHPX integration test. Use only the locally generated Violet Probe.
param([Parameter(Mandatory=$true)][string]$ProbeApk,[string]$Iso,[switch]$Bliss,[string]$ConfigApk,[string]$ExpectedLabel="Android guest is ready")
$ErrorActionPreference='Stop'
$bin=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\violet.exe')).Path
$media=if($Bliss){'Bliss-v16.9.7-x86_64-OFFICIAL-foss-20241011.iso'}else{'android-x86_64-9.0-r2.iso'}
$expected=if($Bliss){'13'}else{'9'}
$hash=if($Bliss){'735cb962ec6bd92b62eb82a812831a38d79a0dfdf12b7973d2d0f7ab001ba68e'}else{'f7eb8fc56f29ad5432335dc054183acf086c539f3990f0b6e9ff58bd6df4604e'}
if (!$Iso) {
    $Iso=Join-Path $PSScriptRoot "..\data\images\$media"
}
if ((Get-FileHash -LiteralPath $Iso -Algorithm SHA256).Hash -ne $hash) {throw "Wrong ISO, expected $media"}
$apk=Get-Item -LiteralPath $ProbeApk
$oldEncoding=$OutputEncoding
$OutputEncoding=[Text.UTF8Encoding]::new($false)
$oldHome=$env:VIOLET_HOME
$oldExec=$env:VIOLET_EXEC
$root=Join-Path ([IO.Path]::GetTempPath()) ('violet-android-test-'+[Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $root) {throw 'Test directory already exists'}
$null=New-Item -ItemType Directory -Path $root
function Invoke-Tool([string]$op,[hashtable]$fields){
    Write-Host "$([DateTime]::Now.ToString('HH:mm:ss')) $op"
    $req=@{id=1;jsonrpc='2.0';method='tools/call';params=@{name=$op;arguments=$fields}}
    $reply=$req |ConvertTo-Json -Depth 6 -Compress | & $bin mcp | ConvertFrom-Json
    if($LASTEXITCODE -or !$reply.result -or $reply.result.isError){throw "$op failed: $($reply.error.message) $($reply.result.content[0].text)"}
    $reply.result.structuredContent
}
function Boot([string]$name) {
    $null=Invoke-Tool instance_start @{name=$name;display='embedded'}
    $r=Invoke-Tool android_wait @{name=$name;timeout=120}
    if(!$r.ready -or $r.release -ne $expected){throw 'Android boot failed'}
    Write-Host ("Android "+$r.release+" "+$r.abi)
    Write-Host ((Invoke-Tool android_info @{name=$name})|ConvertTo-Json -Compress)
    $r.disk
}
function Shutdown([string]$name){
    if(!(Invoke-Tool inventory @{}).instances.$name.run){return}
    $null=Invoke-Tool instance_stop @{name=$name}
    for($j=0;$j -lt 30;$j++){
        Start-Sleep -Seconds 1
        if(!(Invoke-Tool inventory @{}).instances.$name.run){return}
    }
    throw "Shutdown timed out on $name"
}
try{
    $env:VIOLET_HOME=$root
    $env:VIOLET_EXEC='probe,recovered'
    $null=Invoke-Tool inventory @{}
    [IO.File]::Copy((Resolve-Path -LiteralPath $Iso).Path,(Join-Path $root "images\$media"),$false)
    [IO.File]::Copy($apk.FullName,(Join-Path $root 'inbox\probe.apk'),$false)
    [IO.File]::WriteAllBytes((Join-Path $root 'inbox\sample.bin'),[byte[]](0..255)*4096)
    $null=Invoke-Tool instance_create @{name='probe';kind='android';iso=$media;cpu=4;memory_mib=4096;data_gib=4}
    $first=Boot probe
    if($ConfigApk){
        [IO.File]::Copy((Resolve-Path -LiteralPath $ConfigApk).Path,(Join-Path $root 'inbox\config.apk'),$false)
        $set=Invoke-Tool apk_install_set @{name='probe';files=@('probe.apk','config.apk')}
        if(!$set.installed -or $set.parts.Count -ne 2){throw 'Split installation failed'}
        $r=$set.parts[0]
        $paths=Invoke-Tool guest_exec @{name='probe';command='pm path org.violet.probe'}
        if($paths.stdout -notmatch 'split_config.violet.apk'){throw 'Missing configuration split'}
    }else{
        $r=Invoke-Tool apk_install @{name='probe';file='probe.apk'}
    }
    if($r.sha256 -ne (Get-FileHash -LiteralPath $apk.FullName).Hash){throw 'APK hash mismatch'}
    $details=Invoke-Tool app_info @{name='probe';package='org.violet.probe'}
    if(($ConfigApk -and $details.apk_count -ne 2) -or (!$ConfigApk -and $details.apk_count -ne 1)){throw 'Unexpected base/split count'}
    Write-Host ($details|ConvertTo-Json -Compress)
    $null=Invoke-Tool app_start @{name='probe';package='org.violet.probe'}
    $selector=@{name='probe';package='org.violet.probe';text='Violet Probe'}
    $hit=Invoke-Tool android_wait_for $selector
    if($hit.count -ne 1){throw 'Unexpected matches'}
    if(!(Invoke-Tool android_click $selector).tapped){throw 'Missing tap'}
    if(!(Invoke-Tool app_catalog @{name='probe'}).apps.Where({$_.package -eq 'org.violet.probe' -and $_.launchable})){throw 'Missing launchable app'}
    $null=Invoke-Tool instance_pause @{name='probe'}
    if((Invoke-Tool instance_stats @{name='probe'}).status -ne 'paused'){throw 'Not paused'}
    if((Invoke-Tool instance_pause @{name='probe'}).changed){throw 'Pause not idempotent'}
    $null=Invoke-Tool instance_resume @{name='probe'}
    if((Invoke-Tool instance_stats @{name='probe'}).status -ne 'running'){throw 'Not resumed'}
    if((Invoke-Tool android_ui @{name='probe'}).xml -notmatch [regex]::Escape($ExpectedLabel)){throw 'Test Activity missing'}
    if($Bliss){
        $null=Invoke-Tool guest_exec @{name='probe';command='am start -a android.settings.SETTINGS'}
        $null=Invoke-Tool android_click @{name='probe';resource='com.android.settings:id/search_bar_title';timeout=12}
        $null=Invoke-Tool android_wait_for @{name='probe';resource='android:id/search_src_text'}
        $label='Violet '+[char]0x4e2d+[char]0x6587
        $null=Invoke-Tool android_set_text @{name='probe';text=$label}
        $null=Invoke-Tool android_wait_for @{name='probe';text=$label;resource='android:id/search_src_text'}
    }
    $sent=Invoke-Tool guest_push @{name='probe';file='sample.bin';filename='probe data.bin'}
    $back=Invoke-Tool guest_pull @{name='probe';guest_path=$sent.guest_path}
    if($back.bytes -ne 1048576 -or (Get-FileHash -LiteralPath $back.path).Hash -ne $sent.sha256){throw 'File transfer mismatch'}
    "Activity visible. 1 MiB round trip SHA256 $($back.sha256)"
    Shutdown probe
    $null=Invoke-Tool volume_grow @{volume='probe-os';size_gib=6}
    $null=Invoke-Tool checkpoint_create @{name='probe';target='saved'}
    $null=Invoke-Tool checkpoint_restore @{checkpoint='saved';target='recovered'}
    $second=Boot recovered
    if([int](($second -split '\s+')[1]) -le [int](($first -split '\s+')[1])){throw 'Guest /data did not grow'}
    if((Invoke-Tool app_list @{name='recovered'}).packages -notcontains 'org.violet.probe'){throw 'Package lost'}
    $null=Invoke-Tool app_start @{name='recovered';package='org.violet.probe'}
    $selector.name='recovered'
    $null=Invoke-Tool android_wait_for $selector
    $restored=Invoke-Tool guest_pull @{name='recovered';guest_path=$sent.guest_path}
    if($restored.sha256 -ne $sent.sha256){throw 'Snapshot file mismatch'}
    Shutdown recovered
    "Android passed. $first -> $second"
    foreach($n in 'probe','recovered'){
        & $bin instance_remove --name $n --confirm $n |Out-Null
        if($LASTEXITCODE){throw "Failed to retire test profile $n"}
    }
    & $bin checkpoint_remove --checkpoint saved --confirm saved |Out-Null
    if($LASTEXITCODE){throw 'Failed to retire test checkpoint'}
    Remove-Item -LiteralPath (Join-Path $root "images\$media")
}finally{
    foreach($n in 'probe','recovered'){try{Shutdown $n}catch{Write-Warning $_}}
    "Scratch logs: $root"
    $env:VIOLET_EXEC=$oldExec
    $OutputEncoding=$oldEncoding
    $env:VIOLET_HOME=$oldHome
}
