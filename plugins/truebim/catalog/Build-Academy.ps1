#Requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateRange(2019,2027)][int[]] $Years = @(2021,2022,2023,2025,2026,2019,2020,2027,2024),
    [string[]] $CatalogId,
    [hashtable] $RevitApiRoots = @{},
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../../../dist/catalog'),
    [string] $Compiler = (Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe'),
    [switch] $List
)
$ErrorActionPreference = 'Stop'
$ids = @(Get-Content "$PSScriptRoot/academy.json" -Raw | ConvertFrom-Json)
if ($ids.Count -ne 38 -or ($ids | Sort-Object -Unique).Count -ne 38) { throw 'Expected 38 different Academy IDs.' }
foreach ($id in $CatalogId) { if ($id -cnotin $ids) { throw "Unknown Academy ID: $id" } }
if ($CatalogId) { $ids = @($ids | Where-Object { $_ -cin $CatalogId }) }
$catalog = Join-Path $PSScriptRoot 'Build-Standalone.ps1'
$panel = Join-Path $PSScriptRoot '../../vernadskogo/scripts/build.ps1'
$version = ([xml](Get-Content "$PSScriptRoot/../Version.props" -Raw)).Project.PropertyGroup.Version
$failed = @()
foreach ($year in $Years) {
    $available = @(& $catalog -List -RevitYear $year)
    $api = if ($RevitApiRoots.ContainsKey("$year")) { $RevitApiRoots["$year"] }
        elseif ($RevitApiRoots.ContainsKey($year)) { $RevitApiRoots[$year] }
        else { Join-Path $env:ProgramW6432 "Autodesk/Revit $year" }
    $output = Join-Path $OutputDirectory "$year"
    foreach ($id in $ids) {
        $isPanel = $id -eq 'PanelMarking'
        $name = if ($isPanel) { "Vernadskogo-Revit$year-Setup.exe" } else { "TrueBIM-$id-$version.1-Revit$year.exe" }
        $file = Join-Path $output $name
        try {
            if (!$isPanel -and $id -cnotin $available.id) { throw 'Unavailable in catalog' }
            if ($List) {
                [pscustomobject]@{ id = $id; year = $year; file = $name; api = $api }
                continue
            }
            if (Test-Path -LiteralPath $file) { throw 'Use an empty output directory to avoid overwriting an installer.' }
            [void][IO.Directory]::CreateDirectory($output)
            if ($isPanel) {
                & $panel -RevitYear $year -RevitApiRoot $api -InnoCompilerPath $Compiler -InstallerOutput $output
            } else {
                & $catalog -RevitYear $year -RevitApiRoot $api -CatalogId $id -OutputDirectory $output -Compiler $Compiler
            }
            if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $name" }
        }
        catch {
            $failed += "$id/$year"
            Write-Warning "$id/$year : $_"
        }
    }
}
if ($failed.Count) { throw "Failed Academy targets: $($failed -join ', ')" }
