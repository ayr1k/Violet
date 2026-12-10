# Use a disposable, running Android instance. The recording suite uses bench
# with the pointer probe APK and changes its display presets.
param([Parameter(Mandatory)][string]$TestHome,[ValidatePattern('^[a-z0-9_-]{1,40}$')][string]$ResolutionInstance)
$ErrorActionPreference='Stop'
$oldHome=$env:VIOLET_HOME
Push-Location (Join-Path $PSScriptRoot '..')
try{
$env:VIOLET_HOME=(Resolve-Path -LiteralPath $TestHome).Path
$qa=Join-Path $PWD.Path ('.run\display-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($qa)
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$refs=@('WindowsBase','PresentationCore','PresentationFramework') | ForEach-Object {"/r:$fx\WPF\$_.dll"}
$dest=(Resolve-Path target\release).Path
& "$fx\csc.exe" /nologo /target:winexe /win32icon:desktop\Violet.ico /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /out:target\release\DisplaySessionCheck.exe /main:DisplaySessionCheck /r:System.IO.Compression.dll /r:Microsoft.CSharp.dll /r:System.Web.Extensions.dll /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll @refs /resource:src\catalog.json,MediaCatalog /resource:desktop\UpdateKey.xml,UpdateKey /resource:desktop\UpdateKey2.xml,UpdateKey2 /resource:desktop\Artwork.png,Art /resource:desktop\Systems.png,Systems /resource:desktop\Violet.png,Mark /resource:desktop\VioDroid.png,VioMark /resource:desktop\Styles.xaml,Styles desktop\*.cs tests\DisplaySessionCheck.cs
if($LASTEXITCODE){throw 'build'}
Write-Output $qa
$arguments=@(('"'+$qa+'"'))
if($ResolutionInstance){$arguments+=$ResolutionInstance}
$p=Start-Process "$dest\DisplaySessionCheck.exe" -ArgumentList $arguments -PassThru -WindowStyle Hidden
if(!$p.WaitForExit(120000)){throw 'Display session test timed out'}
Get-Content "$qa\result.txt" -Raw
if($p.ExitCode){throw 'Display session validation failed'}
}finally{$env:VIOLET_HOME=$oldHome;Pop-Location}
