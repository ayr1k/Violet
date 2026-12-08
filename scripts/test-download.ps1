# Run from source after build.ps1. -Qemu uses the real catalog in a fresh isolated directory.
param([string]$PreviousDesktop,[switch]$Qemu)
$ErrorActionPreference='Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $qa=Join-Path $PWD.Path ('.run\download-'+[guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($qa)
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror+ /platform:x64 "/out:$qa\DownloadCheck.exe" tests\DownloadCheck.cs
    if($LASTEXITCODE){throw 'Download test build failed'}
    if($PreviousDesktop){
        & "$qa\DownloadCheck.exe" (Resolve-Path -LiteralPath $PreviousDesktop).Path legacy
        if($LASTEXITCODE){throw 'Legacy test failed'}
    }
    Copy-Item -LiteralPath target\release\violet.exe -Destination $qa
    $mode=if($Qemu){'qemu'}else{'offline'}
    & "$qa\DownloadCheck.exe" (Resolve-Path target\release\VioletDesktop.exe).Path $mode
    if($LASTEXITCODE){throw 'Download test failed'}
    "Test output: $qa"
}finally{Pop-Location}
