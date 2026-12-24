# One build per host. Only the selected external command appears in each manifest.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [object[]] $Items,
    [ValidateSet('2022','2024')] [string] $Year,
    [string] $OutputDirectory, [string] $Compiler, [string] $ProductVersion, [string] $DotNet
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '../modules/structures'
$work = Join-Path ([IO.Path]::GetTempPath()) ('TrueBIM-Structures-' + [guid]::NewGuid().ToString('N'))
$payload = Join-Path $work 'payload'
$oldPath = $env:PATH
try {
    $env:PATH = (Split-Path -Parent $DotNet) + ';' + $oldPath
    & (Join-Path $root 'build.ps1') -RevitYear $Year -Destination $payload
    $adapter = "TrueBIM.Structures.Revit$Year.dll"
    foreach ($item in $Items) {
        $id = $item.id
        if ($Year -notin $item.revitYears -or $id -notmatch '^Kr[A-Za-z0-9]+$') { throw "Unsupported command $id" }
        $folder = "TrueBIM.Catalog.$id"
        foreach ($size in 16,32) {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot "icons/$($item.icon)-$size.png") -Destination "$payload/command-$size.png" -Force
        }
        $label = [Security.SecurityElement]::Escape($item.text)
        $lifecycle = if ($item.applicationGuid) {
            @"
  <AddIn Type="Application">
    <Name>TrueBIM · $label</Name>
    <Assembly>$folder\$adapter</Assembly>
    <AddInId>$($item.applicationGuid)</AddInId>
    <FullClassName>TrueBIM.Structures.Revit.CatalogEvents</FullClassName>
    <VendorId>TRBM</VendorId>
  </AddIn>
"@
        }
        $manifest = Join-Path $work "$folder.addin"
        @"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  <AddIn Type="Command">
    <Assembly>$folder\$adapter</Assembly>
    <AddInId>$($item.guid)</AddInId>
    <FullClassName>$($item.command)</FullClassName>
    <Text>$label</Text>
    <VendorId>TRBM</VendorId>
    <VendorDescription>TrueBIM</VendorDescription>
    <LargeImage>$folder\command-32.png</LargeImage>
    <SmallImage>$folder\command-16.png</SmallImage>
  </AddIn>
  $lifecycle
</RevitAddIns>
"@ | Set-Content -Encoding UTF8 -LiteralPath $manifest
        & $Compiler /Q /DStructures=1 "/DRevitYear=$Year" "/DCatalogId=$id" "/DDisplayName=$($item.text)" "/DProductVersion=$ProductVersion" "/DOutputPath=$OutputDirectory" "/DPayload=$payload" "/DManifest=$manifest" (Join-Path $PSScriptRoot 'Standalone.iss')
        if ($LASTEXITCODE) { throw "Installer compilation failed: $id" }
        Write-Host "Built $id for Revit $Year"
    }
}
finally {
    $env:PATH = $oldPath
    if ((Split-Path $work -Parent) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and (Test-Path -LiteralPath $work)) {
        Remove-Item -Recurse -Force -LiteralPath $work
    }
}
