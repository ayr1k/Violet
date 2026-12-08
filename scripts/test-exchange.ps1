# Build the same storage and installer classes as the WPF client. No VM needed.
$ErrorActionPreference='Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
    $null=New-Item target\release -ItemType Directory -Force
    & "$fx\csc.exe" /nologo /codepage:65001 /warnaserror+ /target:exe /out:target\release\ExchangeTests.exe /r:System.Web.Extensions.dll /r:System.IO.Compression.dll desktop\Bridge.cs desktop\BatchFiles.cs desktop\SharedFiles.cs desktop\Packages.cs tests\ExchangeTests.cs
    if($LASTEXITCODE){throw 'Test build failed'}
    & .\target\release\ExchangeTests.exe
    if($LASTEXITCODE){throw 'File workflow tests failed'}
} finally {Pop-Location}
