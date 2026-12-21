#ifndef Payload
  #error Run scripts\build-installer.ps1 with the catalog directory.
#endif

[Setup]
AppId={{69C5DEB8-34EF-461B-BF0C-B7B9C7845709}
AppName=ЛАГАРМА для Revit 2021
AppVersion={#Release}
VersionInfoVersion={#Release}.0
VersionInfoProductVersion={#Release}.0
VersionInfoProductTextVersion={#Release}
AppPublisher=ЛАГАРМА
DefaultDirName={userappdata}\Autodesk\Revit\Addins\2021
UninstallFilesDir={app}\Lagarma2021
UninstallDisplayName=ЛАГАРМА для Revit 2021
CreateUninstallRegKey=RegisterInWindows
UsePreviousAppDir=no
AppendDefaultDirName=no
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=Lagarma-Revit-2021-Setup-{#Release}
Compression=lzma2
SolidCompression=yes
CloseApplications=no
RestartApplications=no
WizardStyle=modern
SetupLogging=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "{#Payload}\Lagarma.Revit2021.dll"; DestDir: "{app}\Lagarma2021"; Flags: ignoreversion
Source: "{#Payload}\Материалы\*"; DestDir: "{app}\Lagarma2021\Материалы"; Flags: ignoreversion recursesubdirs
Source: "Lagarma2021.addin.template"; DestDir: "{app}"; DestName: "Lagarma2021.addin"; Flags: ignoreversion; AfterInstall: WriteRegistration

[Code]
#include "..\..\truebim\installer\CurrentUserProcesses.iss"

function RegisterInWindows: Boolean;
begin
  Result := CompareText(RemoveBackslashUnlessRoot(ExpandConstant('{app}')),
    ExpandConstant('{userappdata}\Autodesk\Revit\Addins\2021')) = 0;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Processes: TRevitProcesses;
  Path: String;
  Previous: AnsiString;
begin
  Result := '';
  ReadCurrentUserRevitSnapshot(Processes);
  if GetArrayLength(Processes) > 0 then
    Result := 'Сохраните работу и закройте Revit, затем повторите установку.';
  Path := ExpandConstant('{app}\Lagarma2021.addin');
  if FileExists(Path) then
    if not LoadStringFromFile(Path, Previous) or
        (Pos('CBB04221-E998-4E34-AB8F-FB7A54B22B70', String(Previous)) = 0) then
      Result := 'Здесь уже есть другой файл Lagarma2021.addin. Файл сохранён без изменений.';
end;

function InitializeUninstall(): Boolean;
var
  Processes: TRevitProcesses;
begin
  ReadCurrentUserRevitSnapshot(Processes);
  Result := GetArrayLength(Processes) = 0;
  if not Result then
    SuppressibleMsgBox('Сначала сохраните работу и закройте Revit.', mbError, MB_OK, IDOK);
end;

procedure WriteRegistration;
var
  Path, AssemblyPath: String;
  Lines: TArrayOfString;
  I, Replaced: Integer;
begin
  Path := ExpandConstant('{app}\Lagarma2021.addin');
  AssemblyPath := ExpandConstant('{app}\Lagarma2021\Lagarma.Revit2021.dll');
  if not FileExists(AssemblyPath) or not LoadStringsFromFile(Path, Lines) then
    RaiseException('Не удалось прочитать файлы надстройки.');
  StringChangeEx(AssemblyPath, '&', '&amp;', True);
  Replaced := 0;
  for I := 0 to GetArrayLength(Lines) - 1 do
    Replaced := Replaced + StringChangeEx(Lines[I], '__DLL__', AssemblyPath, True);
  if (Replaced <> 1) or not SaveStringsToUTF8FileWithoutBOM(Path, Lines, False) then
    RaiseException('Не удалось зарегистрировать ЛАГАРМА в Revit 2021.');
end;
