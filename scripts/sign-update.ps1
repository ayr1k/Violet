param([switch]$Initialize,[string]$Version='1.1.2',[string]$KeyFile,[switch]$Legacy)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Security
$base=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$keyName=if($Legacy){'update-key.dpapi'}else{'update-key-v2.dpapi'}
if(!$KeyFile){$KeyFile=Join-Path $base "data\signing\$keyName"}
$pub=Join-Path $base $(if($Legacy){'desktop\UpdateKey.xml'}else{'desktop\UpdateKey2.xml'})
$dist=Join-Path $base 'dist'
$out=if($Version -eq '1.0.0b1'){Join-Path $dist 'updates-b1-r3'}elseif($Legacy){$dist}else{Join-Path $dist 'updates-v2'}
$rsa=New-Object Security.Cryptography.RSACryptoServiceProvider 3072
$rsa.PersistKeyInCsp=$false
$plain=$null
try{
    if($Initialize){
        if((Test-Path -LiteralPath $KeyFile) -or (Test-Path -LiteralPath $pub)){throw 'Refusing to replace an existing key.'}
        [void][IO.Directory]::CreateDirectory((Split-Path $KeyFile))
        $plain=$rsa.ExportCspBlob($true)
        $sealed=[Security.Cryptography.ProtectedData]::Protect($plain,$null,'CurrentUser')
        $f=[IO.File]::Open($KeyFile,'CreateNew','Write','None')
        try{$f.Write($sealed,0,$sealed.Length);$f.Flush($true)}finally{$f.Dispose()}
        $f=[IO.File]::Open($pub,'CreateNew','Write','None')
        try{$bytes=[Text.Encoding]::UTF8.GetBytes($rsa.ToXmlString($false));$f.Write($bytes,0,$bytes.Length);$f.Flush($true)}finally{$f.Dispose()}
        return
    }
    try{$plain=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($KeyFile),$null,'CurrentUser')}
    catch{throw 'Cannot unlock the signing key. Use the original signing account and computer. Existing feeds were not changed.'}
    $rsa.ImportCspBlob($plain)
    if($rsa.ToXmlString($false) -ne [IO.File]::ReadAllText($pub)){throw 'Signing key mismatch'}
    if ($Version -ne '1.0.0b1' -and $Version -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid version'}
    $name=if($Version -notlike "0.*"){"Violet-$Version-setup-x64.exe"}else{"Violet-$Version-dev-setup-x64.exe"}
    $expected=if($Version -eq "1.0.0b1"){"1.0.0.3"}elseif($Version -eq "1.0.0"){"1.0.0.4"}else{"$Version.0"}
    [void][IO.Directory]::CreateDirectory($out)
    $setup=Join-Path $dist $name
    if($Version -eq "1.0.0b1"){$setup=Join-Path $dist "Violet-1.0.0b1-r3-setup-x64.exe"}
    if([Diagnostics.FileVersionInfo]::GetVersionInfo($setup).FileVersion -ne $expected){throw 'Installer version mismatch'}
    $sha=(Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
    $bytes=[Text.Encoding]::UTF8.GetBytes(($Version,$name,$sha -join [char]10))
    $sig=$rsa.SignData($bytes,'SHA256')
    if(!$rsa.VerifyData($bytes,'SHA256',$sig)){throw 'Signature self-check failed'}
    $feed=@{version=$Version;file=$name;sha256=$sha;signature=[Convert]::ToBase64String($sig)}
    if(!$Legacy){$feed.keyId='v2'}
    function Publish([string]$file,[byte[]]$data){
        $to=Join-Path $out $file
        $temp=Join-Path $out ([guid]::NewGuid().ToString('N')+'.partial')
        try{
            [IO.File]::WriteAllBytes($temp,$data)
            if(Test-Path -LiteralPath $to){[IO.File]::Replace($temp,$to,[System.Management.Automation.Language.NullString]::Value)}else{[IO.File]::Move($temp,$to)}
        }finally{if(Test-Path -LiteralPath $temp){Remove-Item -LiteralPath $temp}}
    }
    if(!$Legacy){
        $payload=[IO.File]::ReadAllBytes($setup)
        $hasher=[Security.Cryptography.SHA256]::Create()
        try{if([BitConverter]::ToString($hasher.ComputeHash($payload)).Replace('-','').ToLowerInvariant() -ne $sha){throw 'Setup changed during signing'}}
        finally{$hasher.Dispose()}
        Publish $name $payload
    }
    Publish 'Violet-update.json' ([Text.Encoding]::UTF8.GetBytes(($feed|ConvertTo-Json -Compress)))
}finally{
    if($plain){[Array]::Clear($plain,0,$plain.Length)}
    $rsa.Dispose()
}
