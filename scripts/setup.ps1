$ErrorActionPreference='Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    python -B scripts/package.py
    if ($LASTEXITCODE){throw 'Packaging failed'}
    $fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
    & "$fx\csc.exe" /nologo /codepage:65001 /target:winexe /win32icon:desktop\Violet.ico /platform:x64 /optimize+ /warnaserror+ /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:Microsoft.CSharp.dll /out:dist\Violet-1.1.1-setup-x64.exe /resource:dist\Violet-1.1.1-windows-x64.zip,VioletPayload /r:System.Web.Extensions.dll desktop\Bridge.cs desktop\VmLifecycle.cs installer\Setup.cs
    if($LASTEXITCODE){throw 'Installer build failed'}
}finally{Pop-Location}
