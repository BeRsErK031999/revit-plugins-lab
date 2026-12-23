#Requires -Version 7.0
# Compile only the production registration code. No access to the live Revit
# add-in folders, uninstall registry or running Revit sessions is required.
param(
    [string] $InnoCompilerPath = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    [string] $PayloadRoot = "$PSScriptRoot\..\..\..\dist\revit"
)
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ("TrueBIM-KR-" + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$include = (Resolve-Path "$PSScriptRoot\..\installer\KrRebar.iss").Path
$source = Join-Path $root 'check.iss'
@"
[Setup]
AppName=KR registration test
AppVersion=1
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
OutputBaseFilename=Check
OutputDir=.
[Code]
#include "$include"
procedure CurStepChanged(CurStep: TSetupStep);
var
  Root, Year: String;
begin
  if CurStep <> ssPostInstall then exit;
  Year := ExpandConstant('{param:year}');
  Root := ExpandConstant('{src}\Проверка & тест\') + Year;
  SaveKrRebarManifest(Year, Root + '\app', Root + '\user', Root + '\machine');
end;
"@ | Set-Content -LiteralPath $source -Encoding utf8BOM
& $InnoCompilerPath /Q $source
if ($LASTEXITCODE) { throw 'Registration test compilation failed.' }

function Test-Registration([bool] $Bundled) {
    $p = Start-Process -FilePath "$root\Check.exe" -WindowStyle Hidden -Wait -PassThru -ArgumentList @(
        '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/year=$year", "/LOG=""$dir\setup.log"""
    )
    if ($p.ExitCode) { throw "Registration failed. See $dir\setup.log" }
    [xml] $written = Get-Content -LiteralPath "$dir\user\TrueBIM.addin" -Raw
    $main = $written.SelectSingleNode('/RevitAddIns/AddIn[Name="TrueBIM"]')
    $kr = $written.SelectNodes('/RevitAddIns/AddIn[Name="KR.Rebar"]')
    if ($main.Assembly -ne "$dir\app\TrueBIM.App.dll" -or $kr.Count -ne [int]$Bundled) {
        throw "Unexpected Revit $year registration under $dir"
    }
    if ($Bundled -and ($kr[0].Assembly -ne "$dir\app\Modules\KR.Rebar\KR.Rebar.Revit$year.dll" -or
        $kr[0].FullClassName -cne 'KR.Rebar.Revit2024.App' -or $kr[0].VendorId -cne 'KRBR' -or
        $kr[0].AddInId -ne '33A29403-6FBC-4A92-A616-BD7C48DB46AB')) {
        throw "Invalid KR.Rebar identity for Revit $year"
    }
}

foreach ($year in '2022','2024') {
    $dir = Join-Path $root "Проверка & тест\$year"
    foreach ($sub in 'user','machine','app\Modules\KR.Rebar') {
        [IO.Directory]::CreateDirectory("$dir\$sub") | Out-Null
    }
    Copy-Item -LiteralPath "$PayloadRoot\$year\TrueBIM.addin" -Destination "$dir\app"
    Copy-Item -LiteralPath "$PayloadRoot\$year\Modules\KR.Rebar\KR.Rebar.Revit$year.dll" -Destination "$dir\app\Modules\KR.Rebar"
    '<RevitAddIns><AddIn><Name>Other</Name></AddIn></RevitAddIns>' | Set-Content "$dir\user\Other.addin"
    Test-Registration $true
    Test-Registration $true
    foreach ($file in 'user\KR.Rebar.addin','machine\Renamed.addin') {
        $path = Join-Path $dir $file
        '<RevitAddIns><AddIn><AddInId>33a29403-6fbc-4a92-a616-bd7c48db46ab</AddInId></AddIn></RevitAddIns>' |
            Set-Content -LiteralPath $path -Encoding unicode
        $hash = (Get-FileHash -LiteralPath $path).Hash
        Test-Registration $false
        if ((Get-FileHash -LiteralPath $path).Hash -ne $hash) { throw "Modified standalone manifest $path" }
        Remove-Item -LiteralPath $path
    }
    Test-Registration $true
    Write-Host "Revit $year registration passed. Test files in $dir"
}
