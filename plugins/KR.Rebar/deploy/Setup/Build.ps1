#Requires -Version 5.1
[CmdletBinding()]
param([string]$Package,[string]$Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if(!$Package){$Package=Join-Path $root 'artifacts\KR.Rebar-Revit2024.zip'}
if(!$Destination){$Destination=Join-Path $root 'artifacts\Setup'}
$Package=(Resolve-Path -LiteralPath $Package).Path
$expected=([IO.File]::ReadAllText("$Package.sha256").Trim() -split '\s+')[0]
if((Get-FileHash -LiteralPath $Package).Hash -ne $expected){throw 'ZIP checksum mismatch'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$dest=[IO.Directory]::CreateDirectory($Destination).FullName
$stage=[IO.Directory]::CreateDirectory((Join-Path $root ('artifacts\SetupBuild\'+[guid]::NewGuid().ToString('N')))).FullName
$names='KR.Rebar.Core.dll','KR.Rebar.Slabs.dll','KR.Rebar.UI.dll','KR.Rebar.Revit2024.dll','KR.Rebar.Pdf.exe'
$zip=[IO.Compression.ZipFile]::OpenRead($Package)
$payload=Join-Path $stage 'payload.zip'
try {
    $outZip=[IO.Compression.ZipFile]::Open($payload,'Create')
    try{
        $version=$null
        $digest=''
        foreach($name in $names){
            $entry=$zip.GetEntry("payload/$name")
            if(!$entry -or $entry.Length -gt 32000000){throw "Missing or unexpected file: $name"}
            $file=Join-Path $stage $name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$file)
            $info=[Reflection.AssemblyName]::GetAssemblyName($file)
            if(!$version){$version=$info.Version}
            if($info.Name -cne [IO.Path]::GetFileNameWithoutExtension($name) -or $info.Version -ne $version){throw "Unexpected assembly: $name"}
            $digest+=(Get-FileHash -LiteralPath $file).Hash
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($outZip,$file,$name)
        }
    }finally{$outZip.Dispose()}
    $credits=Join-Path $stage 'credits.txt'
    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('docs/third-party.md'),$credits)
}finally{$zip.Dispose()}
$sha=[Security.Cryptography.SHA256]::Create()
try{$id='v'+[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::ASCII.GetBytes($digest))).Replace('-','').ToLowerInvariant()}
finally{$sha.Dispose()}
$meta=Join-Path $stage 'BuildInfo.cs'
$code=@"
using System.Reflection;
[assembly:AssemblyTitle("KR.Rebar Setup for Revit 2024")]
[assembly:AssemblyProduct("KR.Rebar")]
[assembly:AssemblyCompany("KR.Rebar")]
[assembly:AssemblyVersion("$version")]
[assembly:AssemblyFileVersion("$version")]
namespace KR.Rebar.Setup { internal static class BuildInfo { internal const string ReleaseId="$id"; } }
"@
[IO.File]::WriteAllText($meta,$code)
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$fileName="KR.Rebar-$($version.ToString(3))-Revit2024-Setup.exe"
$exe=Join-Path $stage $fileName
$refs=@('System.IO.Compression.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationFramework.dll','WPF\PresentationCore.dll') | ForEach-Object { "/reference:$fx\$_" }
$opts=@('/nologo','/target:winexe','/platform:x64','/optimize+','/warnaserror+','/codepage:65001',"/out:$exe",
    "/win32manifest:$PSScriptRoot\app.manifest","/win32icon:$PSScriptRoot\KR.Rebar.ico",
    "/resource:$payload,Payload","/resource:$credits,Credits","/resource:$PSScriptRoot\KR.Rebar.ico,Icon",
    "/resource:$PSScriptRoot\Window.xaml,Layout",$meta,"$PSScriptRoot\Program.cs","$PSScriptRoot\Installer.cs")
& "$fx\csc.exe" @refs @opts
if($LASTEXITCODE -ne 0){throw 'Setup build failed'}
if([Reflection.AssemblyName]::GetAssemblyName($exe).Version -ne $version){throw 'Incorrect setup version'}
$target=Join-Path $dest $fileName
Copy-Item -LiteralPath $exe -Destination $target -Force
$hash=(Get-FileHash -LiteralPath $target).Hash
[IO.File]::WriteAllText("$target.sha256","$hash  $fileName",[Text.Encoding]::ASCII)
[pscustomobject]@{SetupPath=$target;Version=$version;ReleaseId=$id;SHA256=$hash}
