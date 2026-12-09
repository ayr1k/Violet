# Operates only on an already running, dedicated Android 13 profile named bench.
param([Parameter(Mandatory)][string]$TestHome,
      [ValidateSet('stream','direct','compact','rfb','light','demand')][string]$Mode='stream')
$ErrorActionPreference='Stop'
$oldHome=$env:VIOLET_HOME
Push-Location (Join-Path $PSScriptRoot '..')
try{
$env:VIOLET_HOME=(Resolve-Path -LiteralPath $TestHome).Path
$qa=Join-Path $PWD.Path '.run\display'
[void][IO.Directory]::CreateDirectory($qa)
$run=$Mode+'-'+[guid]::NewGuid().ToString('N')
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$refs=@('WindowsBase','PresentationCore','PresentationFramework') | ForEach-Object {"/r:$fx\WPF\$_.dll"}
$viewer=@('desktop\Viewer.cs','desktop\ViewerClipboard.cs','desktop\RfbHextile.cs')
$dest=(Resolve-Path target\release).Path
& "$fx\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ "/out:$dest\Bench.exe" /r:System.Web.Extensions.dll /r:System.Xaml.dll @refs desktop\Bridge.cs desktop\Keymap.cs desktop\KeyboardCapture.cs $viewer tests\DisplayBench.cs
if($LASTEXITCODE){throw 'build'}
$p=Start-Process "$dest\Bench.exe" -ArgumentList "bench $mode `"$qa\$run.json`"" -PassThru -WindowStyle Hidden
if(!$p.WaitForExit(60000)){throw 'bench timed out'}
Get-Content "$qa\$run.json" -Encoding utf8 -Raw
if($p.ExitCode){throw 'bench failed'}
}finally{$env:VIOLET_HOME=$oldHome;Pop-Location}
