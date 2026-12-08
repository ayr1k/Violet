param([switch]$DesktopOnly)
$ErrorActionPreference='Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
 if (!$DesktopOnly) {
    cargo build --release --locked
    if ($LASTEXITCODE) {throw 'Rust build failed'}
 }
 $fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
 $refs=@('WindowsBase','PresentationCore','PresentationFramework') | ForEach-Object {"/r:$fx\WPF\$_.dll"}
 & "$fx\csc.exe" /nologo /target:winexe /win32icon:desktop\Violet.ico /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /out:target\release\VioletDesktop.exe /r:System.IO.Compression.dll /r:Microsoft.CSharp.dll /r:System.Web.Extensions.dll /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll @refs /resource:src\catalog.json,MediaCatalog /resource:desktop\UpdateKey.xml,UpdateKey /resource:desktop\UpdateKey2.xml,UpdateKey2 /resource:desktop\Artwork.png,Art /resource:desktop\Systems.png,Systems /resource:desktop\Violet.png,Mark /resource:desktop\VioDroid.png,VioMark /resource:desktop\Styles.xaml,Styles desktop\*.cs
 if ($LASTEXITCODE) {throw 'Desktop build failed'}
} finally {Pop-Location}
