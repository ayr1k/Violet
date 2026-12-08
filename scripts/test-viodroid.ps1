param([string]$Manager,[string]$Catalog)
# Hidden WPF regression check with a disposable data directory.
$ErrorActionPreference='Stop'
$oldHome=$env:VIOLET_HOME
Push-Location (Join-Path $PSScriptRoot '..')
try{
$qa=Join-Path $PWD.Path ('.run\viodroid-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($qa)
$env:VIOLET_HOME=Join-Path $qa 'home'
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$refs=@('WindowsBase','PresentationCore','PresentationFramework') | ForEach-Object {"/r:$fx\WPF\$_.dll"}
$dest=(Resolve-Path target\release).Path
& "$fx\csc.exe" /nologo /target:exe /win32icon:desktop\Violet.ico /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /out:target\release\VioDroidCheck.exe /main:VioDroidCheck /r:System.IO.Compression.dll /r:Microsoft.CSharp.dll /r:System.Web.Extensions.dll /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll @refs /resource:src\catalog.json,MediaCatalog /resource:desktop\UpdateKey.xml,UpdateKey /resource:desktop\UpdateKey2.xml,UpdateKey2 /resource:desktop\Artwork.png,Art /resource:desktop\Systems.png,Systems /resource:desktop\Violet.png,Mark /resource:desktop\VioDroid.png,VioMark /resource:desktop\Styles.xaml,Styles desktop\*.cs tests\VioDroidCheck.cs
if($LASTEXITCODE){throw 'build'}
$opts=@($qa)
if($Manager){$opts+=@((Resolve-Path -LiteralPath $Manager).Path)}else{$opts+=@('-')}
if($Catalog){$opts+=@((Resolve-Path -LiteralPath $Catalog).Path)}
& "$dest\VioDroidCheck.exe" @opts
if($LASTEXITCODE){throw 'VioDroid checks failed'}
Set-Content -LiteralPath .run\last-viodroid.txt -Value $qa -Encoding utf8
}finally{$env:VIOLET_HOME=$oldHome;Pop-Location}
