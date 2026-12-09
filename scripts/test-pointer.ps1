# Use ONLY an isolated running bench guest with test-apk.py --pointer installed.
# Changes test display presets and reads only the probe's guest log tag.
param([Parameter(Mandatory)][string]$TestHome)
$ErrorActionPreference='Stop'
$oldHome=$env:VIOLET_HOME
Push-Location (Join-Path $PSScriptRoot '..')
try{
$env:VIOLET_HOME=(Resolve-Path -LiteralPath $TestHome).Path
$qa=Join-Path $PWD.Path ('.run\pointer-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($qa)
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$refs=@('WindowsBase','PresentationCore','PresentationFramework') | ForEach-Object {"/r:$fx\WPF\$_.dll"}
$viewer=@('desktop\Viewer.cs','desktop\ViewerClipboard.cs','desktop\RfbHextile.cs')
$dest=(Resolve-Path target\release).Path
& "$fx\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ "/out:$dest\PointerCheck.exe" /r:System.Web.Extensions.dll /r:System.Xaml.dll @refs desktop\Bridge.cs desktop\Keymap.cs desktop\KeyboardCapture.cs $viewer tests\PointerCheck.cs
if($LASTEXITCODE){throw 'build'}
Write-Output $qa
$p=Start-Process "$dest\PointerCheck.exe" -ArgumentList ('"'+$qa+'"') -PassThru -WindowStyle Hidden
if(!$p.WaitForExit(120000)){throw 'Pointer test timed out'}
Get-Content "$qa\result.txt" -Raw
if($p.ExitCode){throw 'Pointer validation failed'}
}finally{$env:VIOLET_HOME=$oldHome;Pop-Location}
