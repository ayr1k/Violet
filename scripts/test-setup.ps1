param([string]$PreviousPackage,[switch]$Signed)
$ErrorActionPreference='Stop'
Push-Location (Join-Path $PSScriptRoot '..')
$prev=$env:VIOLET_HOME
try{
    $env:VIOLET_HOME=$null
    $root=Join-Path $PWD.Path ('.run\setup-test-'+[guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($root)
    $dst=Join-Path $root 'Violet test'
    $exe=(Resolve-Path dist\Violet-1.0.0-setup-x64.exe).Path
    function Setup([string]$op,[bool]$fail=$false){
        $errPath=Join-Path $root ("setup-"+[guid]::NewGuid().ToString("N")+".err")
        $p=Start-Process -RedirectStandardError $errPath -FilePath $exe -ArgumentList @($op,('"'+$dst+'"')) -WindowStyle Hidden -PassThru -Wait
        if(($p.ExitCode -ne 0) -ne $fail){throw "Unexpected $op exit $($p.ExitCode) in $dst $(Get-Content -LiteralPath $errPath -Raw)"}
    }
    Setup --install
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror+ /platform:x64 /target:exe "/out:$root\BrandCheck.exe" /r:Microsoft.CSharp.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll tests\BrandCheck.cs
    if($LASTEXITCODE){throw 'Brand test build failed'}
    & "$root\BrandCheck.exe" $exe $dst
    if($LASTEXITCODE){throw 'Brand or completion check failed'}
    if(Get-ChildItem -LiteralPath $dst -Recurse | Where-Object {$_.Name -match 'VioDroid|\.(apk|iso|qcow2|raw|img)$'}){throw 'Unexpected bundled component or system image'}
    'Violet-only installation verified.'
    & "$dst\examples\verify-local.ps1" -Probe
    $s=(& "$dst\violet.exe" inventory|ConvertFrom-Json)
    if($LASTEXITCODE -or $s.instances.psobject.Properties.Name -or $s.volumes.psobject.Properties.Name){throw 'Fresh install is not empty'}
    & "$dst\examples\smoke.ps1" | Out-Null
    'Fresh installation, WHP, empty catalog, desktop and CLI smoke passed.'
    if($PreviousPackage){
        $dst=Join-Path $root 'old version'
        Expand-Archive -LiteralPath $PreviousPackage -DestinationPath $dst
        [IO.File]::WriteAllText("$dst\portable.flag",'Violet')
    }
    & "$dst\violet.exe" instance_create --kind linux --name uservm --installed-gib 1 | Out-Null
    if($LASTEXITCODE){throw 'Test profile failed'}
    $hash=(Get-FileHash -LiteralPath "$dst\data\state.json").Hash
    $null=New-Item -Type Directory -Path "$dst\runtime"
    Set-Content "$dst\runtime\keep.txt" 'keep'
    Set-Content "$dst\private.txt" 'keep'
    [void][IO.Directory]::CreateDirectory("$dst\VioDroid")
    [IO.File]::WriteAllText("$dst\VioDroid\keep.txt",'independent')
    [IO.File]::WriteAllText("$dst\data\desktop.json",'{"Pins":[],"ListView":true}')
    $prefsHash=(Get-FileHash -LiteralPath "$dst\data\desktop.json").Hash
    function Preserved {
        if([IO.File]::ReadAllText("$dst\VioDroid\keep.txt") -ne 'independent' -or (Get-FileHash -LiteralPath "$dst\data\desktop.json").Hash -ne $prefsHash){throw 'Desktop preferences or independent folder changed'}
        if((Get-FileHash -LiteralPath "$dst\data\state.json").Hash -ne $hash -or !(Test-Path "$dst\runtime\keep.txt") -or !(Test-Path "$dst\private.txt")){throw 'User data changed'}
    }
    Setup --install
    Preserved
    & "$dst\examples\verify-local.ps1"
    # A new process reusing a stale guest PID must not block the updater.
    $record="$dst\data\state.json"
    $saved=[IO.File]::ReadAllBytes($record)
    try{
        $fake=@{instances=@{stale=@{run=@{pid=$PID;born=1}}}}
        [IO.File]::WriteAllText($record,($fake|ConvertTo-Json -Depth 6))
        Setup --install
        $fake.instances.stale.run.born=(Get-Process -Id $PID).StartTime.ToUniversalTime().ToFileTimeUtc()
        [IO.File]::WriteAllText($record,($fake|ConvertTo-Json -Depth 6))
        Setup --install $true
        'Reused PID ignored, matching process identity refused.'
    }finally{[IO.File]::WriteAllBytes($record,$saved)}
    Preserved
    $original=[IO.File]::ReadAllBytes("$dst\README.md")
    Add-Content -LiteralPath "$dst\README.md" -Value 'local edit'
    Setup --install $true
    Preserved
    [IO.File]::WriteAllBytes("$dst\README.md",$original)
    $lock=[IO.File]::OpenRead("$dst\README.md")
    try{Setup --remove $true}finally{$lock.Dispose()}
    & "$dst\examples\verify-local.ps1"
    Setup --remove
    if(Test-Path "$dst\VioletDesktop.exe"){throw 'Uninstall incomplete'}
    Preserved
    Setup --install
    Preserved
    'Upgrade, modified-file refusal, rollback on locked file, removal and reinstallation passed.'
    if($Signed){
        & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$root\UpdateCheck.exe" tests\UpdateCheck.cs
        if($LASTEXITCODE){throw 'Update test build failed'}
        & "$root\UpdateCheck.exe" "$dst\VioletDesktop.exe" (Resolve-Path 'dist\updates-v2').Path "$root\bad"
        if($LASTEXITCODE){throw 'Update verification failed'}
    }
    "Test output: $root"
}finally{$env:VIOLET_HOME=$prev;Pop-Location}
