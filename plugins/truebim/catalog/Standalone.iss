#ifndef RevitYear
#define RevitYear "2024"
#endif

[Setup]
AppId=TrueBIM.Catalog.{#CatalogId}.{#RevitYear}
AppName=TrueBIM · {#DisplayName} (Revit {#RevitYear})
AppVersion={#ProductVersion}
DefaultDirName={userappdata}\Autodesk\Revit\Addins\{#RevitYear}
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
OutputDir={#OutputPath}
OutputBaseFilename=TrueBIM-{#CatalogId}-{#ProductVersion}-Revit{#RevitYear}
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
Source: "{#Payload}\command-*.png"; DestDir: "{app}\TrueBIM.Catalog.{#CatalogId}"; Flags: ignoreversion
Source: "{#Manifest}"; DestDir: "{app}"; Flags: ignoreversion; AfterInstall: ResolveIconPaths

#ifdef Structures
Source: "{#Payload}\TrueBIM.Structures.Pdf.exe"; DestDir: "{app}\TrueBIM.Catalog.{#CatalogId}"; Flags: ignoreversion
Source: "{#Payload}\third-party.md"; DestDir: "{app}\TrueBIM.Catalog.{#CatalogId}"; Flags: ignoreversion
#endif

[Code]
procedure ResolveIconPaths;
var
  Document: Variant;
  Manifest, ImageDirectory: String;
begin
  Manifest := ExpandConstant('{app}\TrueBIM.Catalog.{#CatalogId}.addin');
  ImageDirectory := ExpandConstant('{app}\TrueBIM.Catalog.{#CatalogId}\');
  Document := CreateOleObject('Msxml2.DOMDocument.6.0');
  Document.async := False;
  if not Document.load(Manifest) then RaiseException('Ошибка чтения ' + Manifest);
  if Document.selectNodes('/RevitAddIns/AddIn[@Type="Command"]').length = 0 then Exit;
  Document.selectSingleNode('/RevitAddIns/AddIn[@Type="Command"]/LargeImage').text := ImageDirectory + 'command-32.png';
  Document.selectSingleNode('/RevitAddIns/AddIn[@Type="Command"]/SmallImage').text := ImageDirectory + 'command-16.png';
  Document.save(Manifest);
end;
