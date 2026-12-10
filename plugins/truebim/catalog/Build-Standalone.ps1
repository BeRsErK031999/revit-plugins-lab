[CmdletBinding()]
param(
    [string[]] $CatalogId,
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/catalog'),
    [string] $Compiler = (Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe')
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/resolve-dotnet-sdk.ps1')
$dotnet = Resolve-DotNetSdk
$version = ([xml](Get-Content -Raw (Join-Path $PSScriptRoot '../Version.props'))).Project.PropertyGroup.Version
$installerVersion = "$version.1"
$commands = Get-Content -Raw -Encoding UTF8 (Join-Path $PSScriptRoot 'commands.json') | ConvertFrom-Json
foreach ($id in $CatalogId) {
    if ($id -notin $commands.id) { throw "Unknown command: $id" }
}
$output = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
foreach ($item in $commands) {
    if ($CatalogId -and $item.id -notin $CatalogId) { continue }
    $id = $item.id
    $work = Join-Path ([IO.Path]::GetTempPath()) ('TrueBIM-catalog-' + [guid]::NewGuid().ToString('N'))
    $payload = Join-Path $work 'payload'
    try {
        & $dotnet build (Join-Path $PSScriptRoot 'Standalone.csproj') -c Release -o $payload "-p:BaseIntermediateOutputPath=$work/obj/" "-p:CatalogId=$id" "-p:CommandClass=$($item.command)" "-p:ModulePath=$($item.module)" --nologo
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $id" }
        $library = "TrueBIM.Catalog.$id"
        if (!(Test-Path (Join-Path $payload "$library.dll"))) { throw "Missing assembly: $library" }
        if (Get-ChildItem $payload -Filter 'RevitAPI*.dll') { throw 'Autodesk binaries must not be redistributed.' }
        $assets = Get-Content -Raw (Join-Path $work 'obj/project.assets.json') | ConvertFrom-Json
        foreach ($package in $assets.libraries.PSObject.Properties) {
            $packageName = $package.Name.Split('/')[0]
            if (!(Test-Path (Join-Path $payload "$packageName.dll"))) { continue }
            $notices = foreach ($root in $assets.packageFolders.PSObject.Properties.Name) {
                $directory = Join-Path $root $package.Value.path
                if (Test-Path -LiteralPath $directory) {
                    Get-ChildItem -LiteralPath $directory -File | Where-Object Name -Match '^(LICENSE|THIRD-PARTY-NOTICES)'
                }
            }
            if (!$notices) { throw "Missing third-party license: $packageName" }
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
        $manifest = Join-Path $work "$library.addin"
        @"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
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
  $application
</RevitAddIns>
"@ | Set-Content -Encoding UTF8 -LiteralPath $manifest
        & $Compiler /Qp "/DCatalogId=$id" "/DDisplayName=$($item.text)" "/DProductVersion=$installerVersion" "/DOutputPath=$output" "/DPayload=$payload" "/DManifest=$manifest" (Join-Path $PSScriptRoot 'Standalone.iss')
        if ($LASTEXITCODE -ne 0) { throw "Installer compilation failed: $id" }
    }
    finally {
        if ((Split-Path $work -Parent) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and (Test-Path -LiteralPath $work)) {
            Remove-Item -Recurse -Force -LiteralPath $work
        }
    }
}
