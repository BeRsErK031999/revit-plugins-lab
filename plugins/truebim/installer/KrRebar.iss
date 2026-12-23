{ The bundled application keeps its own AddInId for application-owned Revit data.
  Only TrueBIM.addin is managed here, including on upgrade and rollback. }
function HasSeparateKrRebar(Dir: String; SkipTrueBim: Boolean): Boolean;
var
  Entry: TFindRec;
  Path, Contents: String;
  Doc: Variant;
begin
  Result := False;
  if not FindFirst(AddBackslash(Dir) + '*.addin', Entry) then exit;
  try
    repeat
      if (Entry.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then continue;
      if SkipTrueBim and (CompareText(Entry.Name, 'TrueBIM.addin') = 0) then continue;
      Path := AddBackslash(Dir) + Entry.Name;
      Result := CompareText(Entry.Name, 'KR.Rebar.addin') = 0;
      if not Result then
      begin
        { Check renamed and multi-application manifests as well. }
        Doc := CreateOleObject('Msxml2.DOMDocument.6.0');
        Doc.async := False;
        Doc.resolveExternals := False;
        if Doc.load(Path) then
        begin
          Contents := Doc.text;
          Contents := Uppercase(Contents);
          Result := (Pos('33A29403-6FBC-4A92-A616-BD7C48DB46AB', Contents) > 0) or
            (Pos('KR.REBAR.REVIT2024.APP', Contents) > 0);
        end;
      end;
      if Result then
      begin
        Log('Preserving separate KR.Rebar registration: ' + Path);
        exit;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;

procedure SaveKrRebarManifest(Year, YearDir, UserDir, MachineDir: String);
var
  Doc, Main, Kr, KrAssembly: Variant;
  Adapter, Path: String;
begin
  Path := YearDir + '\TrueBIM.addin';
  Doc := CreateOleObject('Msxml2.DOMDocument.6.0');
  Doc.async := False;
  Doc.resolveExternals := False;
  Doc.preserveWhiteSpace := True;
  if not Doc.load(Path) then RaiseException('Не удалось прочитать ' + Path);
  Main := Doc.selectSingleNode('/RevitAddIns/AddIn[Name="TrueBIM"]/Assembly');
  Main.text := YearDir + '\TrueBIM.App.dll';
  Kr := Doc.selectSingleNode('/RevitAddIns/AddIn[Name="KR.Rebar"]');
  if HasSeparateKrRebar(UserDir, True) or HasSeparateKrRebar(MachineDir, False) then
    Doc.documentElement.removeChild(Kr)
  else
  begin
    Adapter := YearDir + '\Modules\KR.Rebar\KR.Rebar.Revit' + Year + '.dll';
    if not FileExists(Adapter) then RaiseException('Не найден файл ' + Adapter);
    KrAssembly := Kr.selectSingleNode('Assembly');
    KrAssembly.text := Adapter;
  end;
  Doc.save(UserDir + '\TrueBIM.addin');
end;
