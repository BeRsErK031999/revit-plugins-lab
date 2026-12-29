param([string] $InnoCompilerPath = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")

# Exercise the product wizard without installing product files, touching the real
# profile or asking other Revit sessions to close.
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..'))
$out = Join-Path $root 'dist\installer-tests'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$source = Get-Content -LiteralPath (Join-Path $root 'plugins\truebim\installer\TrueBIM.iss') -Raw -Encoding UTF8
$key = 'Software\TrueBIM\SelectionTest-' + [guid]::NewGuid().ToString('N')
$source = $source.Replace('Software\TrueBIM\Ribbon', $key)
$start = $source.IndexOf('  SectionPage: TInputOptionWizardPage;')
$end = $source.IndexOf('function SelectedCommandGroups(')
$wizard = $source.Substring($start, $end - $start).Replace('procedure InitializeWizard;', 'procedure CreatePage;')
$registry = ($source -split '\r?\n' | Where-Object { $_ -like '*ValueName: "EnabledSections"*' })
if (!$registry -or !$registry.Contains($key) -or !$wizard.Contains($key)) { throw 'Expected isolated registry key.' }
$fixture = @"
[Setup]
AppName=TrueBIM Section Test
AppVersion=1
PrivilegesRequired=lowest
CreateAppDir=no
Uninstallable=no
DefaultDirName={tmp}\TrueBIM-SectionTest
CloseApplications=no
RestartApplications=no
OutputDir=.
OutputBaseFilename=SelectionTest
[Tasks]
Name: "common"; Description: "Common"
[Registry]
$registry
[Code]
var
$wizard

procedure InitializeWizard;
var
  I, Mask: Integer;
  Expected, Prev: String;
begin
  CreatePage;
  if SelectedSections('') <> 'BIM,АР,КР,ИСЖ,ЭОМ' then RaiseException('Default selection failed');
  for Mask := 0 to 15 do
  begin
    Expected := 'BIM';
    for I := 0 to 3 do SectionPage.Values[I] := (Mask and (1 shl I)) <> 0;
    if SectionPage.Values[0] then Expected := Expected + ',АР';
    if SectionPage.Values[1] then Expected := Expected + ',КР';
    if SectionPage.Values[2] then Expected := Expected + ',ИСЖ';
    if SectionPage.Values[3] then Expected := Expected + ',ЭОМ';
    Prev := SelectedSections('');
    if Prev <> Expected then RaiseException('Wrong selection ' + Prev);
    if not RegWriteStringValue(HKCU, '$key', 'EnabledSections', Prev) then RaiseException('Cannot save');
    CreatePage;
    if SelectedSections('') <> Expected then RaiseException('Wrong restored selection ' + Expected);
  end;
  if not RegWriteStringValue(HKCU, '$key', 'EnabledSections', 'BIM,ИОС,ТГВ') then RaiseException('Cannot seed legacy value');
  CreatePage;
  if SelectedSections('') <> 'BIM,ИСЖ' then RaiseException('Wrong migrated selection');
  if not RegWriteStringValue(HKCU, '$key', 'EnabledSections', 'BIM,АР') then RaiseException('Cannot seed silent update');
end;
"@
$iss = Join-Path $out 'SelectionTest.iss'
[IO.File]::WriteAllText($iss, $fixture, [Text.UTF8Encoding]::new($true))
& $InnoCompilerPath /Q $iss
if ($LASTEXITCODE -ne 0) { throw 'Cannot compile wizard test.' }
try {
    $run = Start-Process -FilePath (Join-Path $out 'SelectionTest.exe') -ArgumentList '/VERYSILENT /NORESTART /SP- /SUPPRESSMSGBOXES /LOG=selection.log' -WorkingDirectory $out -WindowStyle Hidden -Wait -PassThru
    if ($run.ExitCode -ne 0) { throw "Wizard test failed. See $out\selection.log" }
    if ([Microsoft.Win32.Registry]::GetValue("HKEY_CURRENT_USER\$key", 'EnabledSections', '') -ne 'BIM,АР') {
        throw 'Silent update overwrote the current selection.'
    }
    'PASS: fresh profile, 16 round trips, migration, silent update'
}
finally {
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($key, $false)
}
