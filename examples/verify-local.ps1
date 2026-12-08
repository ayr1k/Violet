# Check the contents of a trusted extracted release. The manifest is not a signature.
param([switch]$Probe)
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$seen=@{}
foreach($line in (Get-Content -LiteralPath "$dir\SHA256SUMS.txt")){
    if($line -notmatch '^([0-9a-f]{64})  ([a-z0-9_./-]+)$'){throw 'Unexpected checksum record'}
    $expected=$Matches[1];$name=$Matches[2]
    if($seen.ContainsKey($name) -or $name.Contains('..') -or $name.StartsWith('/')){throw 'Unsafe checksum path'}
    $seen[$name]=$true
    $file=Get-Item -LiteralPath (Join-Path $dir $name)
    if($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
       !(($file.FullName).StartsWith($dir+'\',[StringComparison]::OrdinalIgnoreCase))){throw "Invalid release entry $name"}
    if((Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash -ne $expected){throw "Checksum mismatch $name"}
}
foreach($required in 'VioletDesktop.exe','violet.exe','VioletClassic.exe','prepare-local.ps1','README.md','VALIDATION.md','examples/verify-local.ps1'){
    if(!$seen.ContainsKey($required)){throw "Missing release entry $required"}
}
$probePassed=$null
if($Probe){
    $hostResult=& "$dir\violet.exe" host_probe
    if($LASTEXITCODE -or ($hostResult|ConvertFrom-Json).ax -ne '0x5649'){throw 'WHPX probe failed'}
    $probePassed=$true
}
[pscustomobject]@{files_verified=$seen.Count;whpx=$probePassed;portable=(Test-Path -LiteralPath "$dir\portable.flag")} |ConvertTo-Json -Compress
