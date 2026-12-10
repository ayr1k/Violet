# Offline preparation only. Never creates an instance or provisions a virtual disk.
param([string]$Downloads = (Join-Path $HOME 'Downloads'), [string]$SevenZip,
    [ValidateSet('Android13','Android12L','Android9','Android81','UbuntuServer','UbuntuDesktop','Xubuntu','MintCinnamon','MintXfce','MintDebian','Fedora','SystemRescue','Alpine')][string[]]$Images=@(), [switch]$SkipEngine,[switch]$RepairEngine)
$ErrorActionPreference='Stop'
$tool=Join-Path $PSScriptRoot 'VioletDesktop.exe'
if (!(Test-Path -LiteralPath $tool -PathType Leaf)) {throw 'Run this script from the extracted Violet distribution.'}
$ids=@()
if($RepairEngine){$ids+='RepairQEMU'}elseif(!$SkipEngine){$ids+='QEMU'}
$ids+=$Images
if(!$ids.Count){throw 'Choose an image or omit -SkipEngine.'}
$folder=(Resolve-Path -LiteralPath $Downloads).Path
$zip=if($SevenZip){(Resolve-Path -LiteralPath $SevenZip).Path}else{'auto'}
# A pipeline waits for the GUI executable and preserves diagnostic output.
& $tool --prepare $folder $zip ($ids -join ',') | Out-Host
if ($LASTEXITCODE -ne 0){throw 'Preparation failed. Check the source files and 7-Zip.'}
'Ready. Open VioletDesktop.exe to create your own instance.'
