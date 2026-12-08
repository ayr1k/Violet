param([Parameter(Mandatory=$true)][string]$VioDroidSource)
$ErrorActionPreference='Stop'
$source=(Resolve-Path -LiteralPath $VioDroidSource).Path
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$out=Join-Path $root ('.run\interop-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($out)
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$refs=@('WindowsBase','PresentationCore','PresentationFramework') | ForEach-Object {"/r:$fx\WPF\$_.dll"}
Push-Location $source
try {
    & "$fx\csc.exe" /nologo /platform:x64 /codepage:65001 /optimize+ /unsafe+ /warnaserror+ /define:MANAGED /target:exe /main:VioDroidInterop "/out:$out\Interop.exe" /r:Microsoft.CSharp.dll /r:System.IO.Compression.dll /r:System.Web.Extensions.dll /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll @refs /resource:assets\VioDroid.png,Brand /resource:assets\VioDroid.ico,TrayIcon src\*.cs vendor\*.cs integration\VioContract.cs "$root\tests\VioDroidInterop.cs"
    if($LASTEXITCODE){throw 'Managed interoperability build failed'}
}finally{Pop-Location}
& "$out\Interop.exe" "$root\target\release\VioletDesktop.exe" $out
if($LASTEXITCODE){throw 'Violet and VioDroid contract mismatch'}
