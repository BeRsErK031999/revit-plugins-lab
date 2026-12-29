[CmdletBinding()]
param(
    [string[]] $CatalogId,
    [switch] $List,
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/catalog'),
    [string] $Compiler = (Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe'),
    [string] $RevitApiRoot,
    [ValidateSet('2019','2020','2021','2022','2023','2024','2025','2026','2027')] [string] $RevitYear = '2024'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/resolve-dotnet-sdk.ps1')
. (Join-Path $PSScriptRoot '../../Invoke-RevitBuild.ps1')
$version = ([xml](Get-Content -Raw (Join-Path $PSScriptRoot '../Version.props'))).Project.PropertyGroup.Version
$installerVersion = "$version.1"
$commands = @(Get-Content -Raw -Encoding UTF8 (Join-Path $PSScriptRoot 'commands.json') | ConvertFrom-Json)
$definitions = Get-ChildItem -Path (Join-Path $PSScriptRoot 'modules/*/command.json') -File | Sort-Object FullName
foreach ($definition in $definitions) {
    $item = Get-Content -Raw -Encoding UTF8 -LiteralPath $definition.FullName | ConvertFrom-Json
    if ($item.id -cne $definition.Directory.Name -or $item.id -in $commands.id -or $item.guid -in $commands.guid) {
        throw "Conflicting catalog definition in $($definition.FullName)"
    }
    $commands += $item
}
$structures = Get-Content -Raw -Encoding UTF8 (Join-Path $PSScriptRoot '../modules/structures/module.json') | ConvertFrom-Json
foreach ($item in $structures.commands) {
    if ($item.id -in $commands.id -or $item.guid -in $commands.guid) { throw "Duplicate catalog entry $($item.id)" }
    $commands += $item
}
foreach ($id in $CatalogId) {
    if ($id -notin $commands.id) { throw "Unknown command: $id" }
}
$unsupported = @($commands | Where-Object { $_.revitYears -and $RevitYear -notin $_.revitYears })
if ($List) {
    $commands | Where-Object { $_.id -notin $unsupported.id -and (!$CatalogId -or $_.id -in $CatalogId) } |
        Sort-Object id | Select-Object id, text, command, @{ Name = 'RevitYear'; Expression = { $RevitYear } }
    return
}
$dotnet = Resolve-DotNetSdk
if (!$RevitApiRoot) { $RevitApiRoot = Join-Path $env:ProgramW6432 "Autodesk/Revit $RevitYear" }
$RevitApiRoot = (Resolve-Path -LiteralPath $RevitApiRoot).Path
foreach ($item in $unsupported) {
    if ($item.id -in $CatalogId) { throw "$($item.id) does not support Revit $RevitYear." }
    if (!$CatalogId) { Write-Warning "Skipping $($item.id) for Revit $RevitYear." }
}
$output = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$selected = @($structures.commands | Where-Object {
    (!$CatalogId -or $_.id -in $CatalogId) -and $RevitYear -in $_.revitYears
})
if ($selected.Count) {
    & (Join-Path $PSScriptRoot 'Build-StructuresCatalog.ps1') -Items $selected -Year $RevitYear -OutputDirectory $output -Compiler $Compiler -ProductVersion $installerVersion -DotNet $dotnet
}
foreach ($item in $commands) {
    if ($item.id -in $structures.commands.id) { continue }
    if ($CatalogId -and $item.id -notin $CatalogId) { continue }
    if ($item.id -in $unsupported.id) { continue }
    $id = $item.id
    $work = Join-Path ([IO.Path]::GetTempPath()) ('TrueBIM-catalog-' + [guid]::NewGuid().ToString('N'))
    $payload = Join-Path $work 'payload'
    try {
        [IO.Directory]::CreateDirectory($work) | Out-Null
        $contract = Join-Path $work 'CatalogEntryPoints.cs'
        $checks = @(
            if (!$item.applicationOnly) { "static IExternalCommand Command(TrueBIM.App.Commands.$($item.command) value) => value;" }
            if ($item.application) { "static IExternalApplication Application($($item.application) value) => value;" }
            if ($item.availability) { "static IExternalCommandAvailability Availability(TrueBIM.App.Commands.$($item.availability) value) => value;" }
        )
        @('using Autodesk.Revit.UI;', 'internal static class CatalogEntryPoints {') + $checks + '}' | Set-Content -Encoding UTF8 -LiteralPath $contract
        Invoke-RevitBuild $dotnet $RevitYear $work @(
            (Join-Path $PSScriptRoot 'Standalone.csproj'), '-c', 'Release', '-o', $payload, '--nologo',
            "-p:BaseIntermediateOutputPath=$work/obj/", "-p:CatalogContract=$contract",
            "-p:RevitYear=$RevitYear", "-p:RevitApiRoot=$RevitApiRoot", "-p:CatalogId=$id",
            "-p:CommandClass=$($item.command)", "-p:ModulePath=$($item.module)"
        )
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $id" }
        $library = "TrueBIM.Catalog.$id"
        if (!(Test-Path (Join-Path $payload "$library.dll"))) { throw "Missing assembly: $library" }
        if (Get-ChildItem $payload -Filter 'RevitAPI*.dll') { throw 'Autodesk binaries must not be redistributed.' }
        $assets = Get-Content -Raw (Join-Path $work 'obj/project.assets.json') | ConvertFrom-Json
        foreach ($package in $assets.libraries.PSObject.Properties) {
            $packageName = $package.Name.Split('/')[0]
            $shipsLibrary = @($package.Value.files | Where-Object {
                $_ -match '^(lib|runtimes)/.+\.dll$' -and (Test-Path -LiteralPath (Join-Path $payload ([IO.Path]::GetFileName($_))))
            }).Count -gt 0
            if (!$shipsLibrary) { continue }
            if (Get-ChildItem (Join-Path $payload "Licenses/$packageName/LICENSE*") -File -ErrorAction SilentlyContinue) { continue }
            $notices = foreach ($root in $assets.packageFolders.PSObject.Properties.Name) {
                $directory = Join-Path $root $package.Value.path
                if (Test-Path -LiteralPath $directory) {
                    Get-ChildItem -LiteralPath $directory -File | Where-Object Name -Match '^(LICENSE|THIRD-PARTY-NOTICES|NOTICE)'
                }
            }
            if (!($notices | Where-Object Name -Match '^LICENSE')) {
                $licensePaths = @("modules/$id/Licenses/$packageName", "Licenses/$packageName")
                if ($packageName -in @('System.Buffers', 'System.Memory', 'System.Numerics.Vectors', 'System.Runtime.CompilerServices.Unsafe')) {
                    # The pinned maintenance packages share Microsoft's MIT license.
                    $licensePaths += 'Licenses/Microsoft.Bcl.HashCode'
                }
                foreach ($path in $licensePaths) {
                    $provided = Get-ChildItem (Join-Path $PSScriptRoot "$path/*") -File -ErrorAction SilentlyContinue
                    if ($provided | Where-Object Name -Match '^LICENSE') {
                        $notices = @($notices | Where-Object { $_ }) + $provided
                        break
                    }
                }
            }
            if (!($notices | Where-Object Name -Match '^LICENSE')) { throw "Missing third-party license: $packageName" }
            $licenses = [IO.Directory]::CreateDirectory((Join-Path $payload "Licenses/$packageName")).FullName
            $notices | Copy-Item -Destination $licenses
        }
        $label = [Security.SecurityElement]::Escape($item.text)
        $availability = if ($item.availability) { "<AvailabilityClassName>TrueBIM.App.Commands.$($item.availability)</AvailabilityClassName>" }
        $application = if ($item.application) {
            @"
  <AddIn Type="Application">
    <Name>$label</Name>
    <Assembly>$library\$library.dll</Assembly>
    <AddInId>$($item.applicationGuid)</AddInId>
    <FullClassName>$($item.application)</FullClassName>
    <VendorId>TBIM</VendorId>
  </AddIn>
"@
        }
        foreach ($size in 16,32) {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot "icons/$($item.icon)-$size.png") -Destination (Join-Path $payload "command-$size.png")
        }
        if ($item.applicationOnly -and !$application) { throw "Missing application entry for $id" }
        $command = if (!$item.applicationOnly) {
            @"
  <AddIn Type="Command">
    <Assembly>$library\$library.dll</Assembly>
    <AddInId>$($item.guid)</AddInId>
    <FullClassName>TrueBIM.App.Commands.$($item.command)</FullClassName>
    <Text>$label</Text>
    <VendorId>TBIM</VendorId>
    <VendorDescription>TrueBIM</VendorDescription>
    $availability
    <LargeImage>$library\command-32.png</LargeImage>
    <SmallImage>$library\command-16.png</SmallImage>
  </AddIn>
"@
        }
        $manifest = Join-Path $work "$library.addin"
        @"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  $command
  $application
</RevitAddIns>
"@ | Set-Content -Encoding UTF8 -LiteralPath $manifest
        & $Compiler /Qp "/DRevitYear=$RevitYear" "/DCatalogId=$id" "/DDisplayName=$($item.text)" "/DProductVersion=$installerVersion" "/DOutputPath=$output" "/DPayload=$payload" "/DManifest=$manifest" (Join-Path $PSScriptRoot 'Standalone.iss')
        if ($LASTEXITCODE -ne 0) { throw "Installer compilation failed: $id" }
    }
    finally {
        if ((Split-Path $work -Parent) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and (Test-Path -LiteralPath $work)) {
            Remove-Item -Recurse -Force -LiteralPath $work
        }
    }
}
