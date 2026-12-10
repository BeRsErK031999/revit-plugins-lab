[Setup]
AppId=TrueBIM.Catalog.{#CatalogId}.2024
AppName=TrueBIM · {#DisplayName} (Revit 2024)
AppVersion={#ProductVersion}
DefaultDirName={userappdata}\Autodesk\Revit\Addins\2024
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
OutputDir={#OutputPath}
OutputBaseFilename=TrueBIM-{#CatalogId}-{#ProductVersion}-Revit2024
UninstallFilesDir={app}\TrueBIM.Catalog.{#CatalogId}\Uninstall
Compression=lzma2
SolidCompression=yes
CloseApplications=no
SetupLogging=yes

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "{#Payload}\*.dll"; DestDir: "{app}\TrueBIM.Catalog.{#CatalogId}"; Flags: ignoreversion
Source: "{#Payload}\Licenses\*"; DestDir: "{app}\TrueBIM.Catalog.{#CatalogId}\Licenses"; Flags: recursesubdirs ignoreversion skipifsourcedoesntexist
Source: "{#Manifest}"; DestDir: "{app}"; Flags: ignoreversion
