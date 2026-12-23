// Pass /DPackageDir=<verified, extracted release> and /DOutputPath=<directory>.
#define Version GetStringFileInfo(PackageDir + "\ModelSheetPublisher.bundle\Contents\Windows\net48\ModelSheetPublisher.dll", "ProductVersion")
[Setup]
AppName=Model Sheet Publisher
AppVersion={#Version}
InfoBeforeFile={#PackageDir}\THIRD-PARTY-NOTICES.txt
OutputDir={#OutputPath}
OutputBaseFilename=ModelSheetPublisher-{#ReleaseVersion}-AutoCAD2021-2026
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
CloseApplications=no
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "{#PackageDir}\ModelSheetPublisher.bundle\*"; DestDir: "{tmp}\publisher\ModelSheetPublisher.bundle"; Flags: dontcopy recursesubdirs
Source: "{#PackageDir}\Verify-Package.ps1"; DestDir: "{tmp}\publisher"; Flags: dontcopy
Source: "{#PackageDir}\SHA256SUMS.txt"; DestDir: "{tmp}\publisher"; Flags: dontcopy
Source: "{#PackageDir}\Install.ps1"; DestDir: "{tmp}\publisher"; Flags: dontcopy
Source: "{#PackageDir}\Licenses\*"; DestDir: "{localappdata}\ModelSheetPublisher\Licenses"; Flags: recursesubdirs ignoreversion
Source: "{#PackageDir}\THIRD-PARTY-NOTICES.txt"; DestDir: "{localappdata}\ModelSheetPublisher"; Flags: ignoreversion

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
begin
  ExtractTemporaryFiles('{tmp}\publisher\*');
  if not ExecAndLogOutput(ExpandConstant('{sysnative}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command ' +
    '"$env:PSModulePath = Join-Path $PSHOME Modules; & .\Install.ps1"',
    ExpandConstant('{tmp}\publisher'), SW_HIDE, ewWaitUntilTerminated, ExitCode, nil) then
    Result := 'Не удалось запустить установку Model Sheet Publisher.'
  else if ExitCode <> 0 then
    Result := 'Установка не завершена. Закройте AutoCAD и Core Console и проверьте журнал установки.';
end;
