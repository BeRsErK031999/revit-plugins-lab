#Requires -Version 7.2
# Read PE metadata without loading an Autodesk assembly into PowerShell.
[CmdletBinding()]
param(
    [string] $RevitRoot = (Join-Path $PSScriptRoot '../../../dist/revit'),
    [string] $CatalogDirectory,
    [string] $Unpacker,
    [string[]] $Years = @('2021','2022','2024'),
    [switch] $StructuresOnly,
    [switch] $AcademyOnly,
    [string] $EvidencePath
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..'
$version = ([xml](Get-Content -Raw "$root/Version.props")).Project.PropertyGroup.Version
$structures = (Get-Content "$root/modules/structures/module.json" -Raw | ConvertFrom-Json).commands
$ribbon = Get-Content "$root/src/TrueBIM.App/TrueBimRibbonButtonDefinition.cs" -Raw
$definitions = @(Get-Content -Raw "$root/catalog/commands.json" | ConvertFrom-Json) +
    @(Get-ChildItem "$root/catalog/modules/*/command.json" | ForEach-Object { Get-Content $_ -Raw | ConvertFrom-Json })
$all = $definitions + $structures
$keys = @{}
foreach ($item in $all) {
    foreach ($key in @($item.guid, $item.applicationGuid) | Where-Object { $_ }) {
        $guid = [guid]$key
        if ($keys.ContainsKey($guid)) { throw "Duplicate GUID $key on $($item.id)" }
        $keys[$guid] = $item.id
    }
}
foreach ($hit in [regex]::Matches($ribbon,'nameof\((\w+Command)\)')) {
    $cmd = $hit.Groups[1].Value
    if ($cmd -notin 'CheckForUpdatesCommand','OpenTrueBimLogsCommand' -and $cmd -notin $definitions.command) {
        throw "Missing separate package for $cmd"
    }
}

function Read-EntryPoints([string] $File, [int] $Year, [switch] $IncludeInternal) {
    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($File))
    try {
        $md = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $api = foreach ($h in $md.AssemblyReferences) {
            $reference = $md.GetAssemblyReference($h)
            if ($md.GetString($reference.Name) -in 'RevitAPIUI','RevitAPI') {
                if ($reference.Version.Major -ne $Year - 2000) { throw "Wrong Revit API in $File" }
                $md.GetString($reference.Name)
            }
        }
        if ('RevitAPIUI' -notin $api) { throw "Missing Revit UI reference in $File" }
        foreach ($h in $md.TypeDefinitions) {
            $t = $md.GetTypeDefinition($h)
            if (!$IncludeInternal -and ($t.Attributes -band [Reflection.TypeAttributes]::Public) -eq 0) { continue }
            $md.GetString($t.Namespace) + '.' + $md.GetString($t.Name)
        }
    }
    finally { $pe.Dispose() }
}

if ($AcademyOnly) {
    if ($StructuresOnly -or !$CatalogDirectory) { throw 'Specify -CatalogDirectory with -AcademyOnly, without -StructuresOnly.' }
    if (!$PSBoundParameters.ContainsKey('Years')) { $Years = 2019..2027 }
    $academy = @(Get-Content "$root/catalog/academy.json" -Raw | ConvertFrom-Json)
    if ($academy.Count -ne 38 -or ($academy | Sort-Object -Unique).Count -ne 38) { throw 'Unexpected Academy catalog' }
} else {
    foreach ($required in '2022','2024') {
        if (!(Test-Path -LiteralPath (Join-Path $RevitRoot "$required/TrueBIM.App.dll"))) { throw "Missing TrueBIM for $required" }
    }
    foreach ($dir in Get-ChildItem -LiteralPath $RevitRoot -Directory) {
        $year = $dir.Name
        if ($year -notmatch '^20\d\d$') { continue }
        $base = $dir.FullName
        [xml] $manifest = Get-Content "$base/TrueBIM.addin" -Raw
        $app = $manifest.RevitAddIns.AddIn
        if (@($app).Count -ne 1 -or $app.Type -ne 'Application' -or $app.FullClassName -cne 'TrueBIM.App.App' -or
            $app.VendorId -cne 'TRBM' -or $app.AddInId -ne '8F8E8CC7-D3C9-49BA-8F40-AD0F2F8D32F7' -or
            (Get-ChildItem $base -Recurse -Filter 'KR.Rebar*')) { throw "Unexpected registration for $year" }
        $path = "$base/Modules/Structures"
        $commands = @($structures | Where-Object { $year -in $_.revitYears })
        if ((Test-Path $path) -ne ($commands.Count -gt 0)) { throw "Unexpected Structures payload for $year" }
        $hostTypes = Read-EntryPoints "$base/TrueBIM.App.dll" $year -IncludeInternal
        if (('TrueBIM.App.StructuresRuntime' -cin $hostTypes) -ne ($commands.Count -gt 0)) { throw "Wrong host integration for $year" }
        if (!$commands.Count) { continue }
        $dll = "$path/TrueBIM.Structures.Revit$year.dll"
        $types = Read-EntryPoints $dll $year
        $exports = @($types | Where-Object { $_ -match 'Command$' })
        if (Compare-Object $exports $commands.command) { throw "Exported commands differ from module.json in $year" }
        foreach ($item in $commands) {
            if ($item.id -eq 'KrOpenings') {
                if (!$ribbon.Contains('nameof(SlabOpeningsCommand)')) { throw 'Missing shared openings command' }
            }
            elseif (!$ribbon.Contains('"TrueBIM_' + $item.id + '", "' + $item.text + '", "' + $item.command + '"')) {
                throw "Ribbon definition differs from $($item.id)"
            }
        }
        Write-Host "TrueBIM $year checked $($exports.Count) structural tools"
    }
    if (!$CatalogDirectory) { return }
}
if (!$Unpacker) { throw 'Pass the path to innounp.exe with -Unpacker' }
$work = Join-Path ([IO.Path]::GetTempPath()) ('TrueBIM-check-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$count = 0
$evidence = @()
try {
    foreach ($year in $Years) {
        $items = & "$root/catalog/Build-Standalone.ps1" -List -RevitYear $year
        if ($AcademyOnly) {
            $items = @($items | Where-Object id -cin $academy) + @([pscustomobject]@{ id = 'PanelMarking' })
            if (Compare-Object $academy $items.id -CaseSensitive) { throw "Incomplete Academy catalog for $year" }
        }
        foreach ($item in $items) {
            $id = $item.id
            $kr = $id -in $structures.id
            if ($StructuresOnly -and !$kr) { continue }
            $definition = $all | Where-Object id -eq $id
            $directory = if ($AcademyOnly) { Join-Path $CatalogDirectory "$year" } else { $CatalogDirectory }
            $exe = if ($id -eq 'PanelMarking') { Join-Path $directory "Vernadskogo-Revit$year-Setup.exe" }
                else { Join-Path $directory "TrueBIM-$id-$version.1-Revit$year.exe" }
            if (!(Test-Path -LiteralPath $exe)) { throw "Missing $exe" }
            $folder = Join-Path $work "$year-$id"
            & $Unpacker -x -q -y "-d$folder" $exe *> "$work/unpack.log"
            if ($LASTEXITCODE) { throw "Could not extract $exe" }
            $base = Join-Path $folder '{app}'
            if ($id -eq 'PanelMarking') {
                # This installer creates its manifest at install time, not during compilation.
                $dll = Join-Path $base 'Vernadskogo.App.dll'
                if ('Vernadskogo.App.App' -cnotin (Read-EntryPoints $dll $year) -or
                    (Get-ChildItem $base -Recurse -Filter 'RevitAPI*.dll')) { throw "Invalid panel package $exe" }
                $evidence += [pscustomobject]@{ id=$id; year=[int]$year; hash=(Get-FileHash $exe).Hash
                    dllSha=(Get-FileHash $dll).Hash; manifest='generated-at-install' }
                $count++
                continue
            }
            $name = "TrueBIM.Catalog.$id"
            if (@(Get-ChildItem $base -Recurse -Filter '*.addin').Count -ne 1 -or
                (Get-ChildItem $base -Recurse -Filter 'RevitAPI*.dll')) { throw "Unexpected files in $exe" }
            [xml] $manifest = Get-Content -LiteralPath "$base/$name.addin" -Raw
            $entries = @($manifest.RevitAddIns.AddIn)
            $commands = @($entries | Where-Object Type -eq Command)
            $apps = @($entries | Where-Object Type -eq Application)
            if ($commands.Count -ne [int](!$definition.applicationOnly) -or $apps.Count -ne [int]([bool]$definition.applicationGuid) -or
                $commands.Count + $apps.Count -ne $entries.Count) { throw "Unexpected entry count in $exe" }
            if (($apps.Count -gt 0 -and $apps[0].AddInId -ne $definition.applicationGuid) -or
                ($commands.Count -gt 0 -and $commands[0].AddInId -ne $definition.guid)) { throw "Wrong registration in $exe" }
            foreach ($entry in $entries) {
                if ($keys[[guid]$entry.AddInId] -ne $id) { throw "Wrong AddInId in $exe" }
                if ($AcademyOnly -and ($entry.Assembly -cne "$name\$name.dll" -or $entry.VendorId -cne 'TBIM')) {
                    throw "Wrong assembly or vendor in $exe"
                }
                if ($AcademyOnly -and $entry.Type -eq 'Application' -and $entry.FullClassName -cne $definition.application) {
                    throw "Wrong application in $exe"
                }
                $dll = Join-Path $base $entry.Assembly
                $types = Read-EntryPoints $dll $year
                if ($entry.FullClassName -cnotin $types -or ($entry.AvailabilityClassName -and $entry.AvailabilityClassName -cnotin $types)) {
                    throw "Missing public class in $dll"
                }
                if ($entry.Type -eq 'Command') {
                    $expected = if ($kr) { $item.command } else { 'TrueBIM.App.Commands.' + $item.command }
                    if ($entry.FullClassName -cne $expected -or $entry.Text -cne $item.text) { throw "Wrong command in $exe" }
                }
                if ($kr -and $entry.VendorId -cne 'TRBM') { throw "Wrong vendor in $exe" }
            }
            if ($kr) {
                foreach ($part in 'Core.dll','UI.dll','Slabs.dll',"Revit$year.dll",'Pdf.exe') {
                    $file = "TrueBIM.Structures.$part"
                    $shared = Join-Path $RevitRoot "$year/Modules/Structures/$file"
                    if ((Get-FileHash "$base/$name/$file").Hash -ne (Get-FileHash $shared).Hash) {
                        throw "Different module binary in $exe ($part)"
                    }
                }
            }
            if ($AcademyOnly) {
                foreach ($icon in 'command-16.png','command-32.png') {
                    if (!(Test-Path -LiteralPath "$base/$name/$icon")) { throw "Missing $icon in $exe" }
                }
                if ($id -eq 'Print' -and !(Test-Path -LiteralPath "$base/$name/TrueBIM.PrintOutput.x64.dll")) {
                    throw "Missing print helper in $exe"
                }
                $evidence += [pscustomobject]@{ id=$id; year=[int]$year; hash=(Get-FileHash $exe).Hash
                    dllSha=(Get-FileHash $dll).Hash; manifest='validated' }
            }
            $count++
        }
        if ($AcademyOnly -and $EvidencePath) { ConvertTo-Json -InputObject $evidence | Set-Content -LiteralPath $EvidencePath }
    }
    if (!$count) { throw "No packages selected" }
    Write-Host "PASS $count standalone packages"
}
finally {
    if ((Split-Path $work -Parent) -eq [IO.Path]::GetTempPath().TrimEnd('\')) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
