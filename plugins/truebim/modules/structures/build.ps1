#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$RevitDir,
    [string]$OfflinePackages,
    [switch]$TestUI,
    [string]$Destination,
    [ValidateSet('2022','2024')][string]$RevitYear = '2024'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    if (!$RevitDir) { $RevitDir = "$env:ProgramW6432\Autodesk\Revit $RevitYear" }
    if ($OfflinePackages) { $source = (Resolve-Path -LiteralPath $OfflinePackages).Path }
    $api = @{}
    # Do not silently substitute a reference package for a user-specified installation.
    $referenceOnly = $RevitYear -eq '2022' -and $OfflinePackages -and !$PSBoundParameters.ContainsKey('RevitDir') -and
        !(Test-Path -LiteralPath (Join-Path $RevitDir 'RevitAPI.dll'))
    if ($referenceOnly) { Write-Host 'Using offline Revit 2022 reference assemblies (Nice3point 2022.1.80).' }
    $versions = foreach ($lib in @('RevitAPI', 'RevitAPIUI')) {
        $directory = $RevitDir
        if ($referenceOnly) {
            $directory = Join-Path $source "nice3point.revit.api.$($lib.ToLowerInvariant())\2022.1.80\ref\net48"
        }
        $file = Get-Item -LiteralPath (Join-Path $directory "$lib.dll")
        if ($file.VersionInfo.FileMajorPart -ne ([int]$RevitYear - 2000)) { throw "Expected Revit $RevitYear API: $lib" }
        $api[$lib] = $file.FullName
        $file.VersionInfo.FileVersion
    }
    if ($versions[0] -ne $versions[1]) { throw 'Revit API versions differ.' }
    Write-Host "Revit API $($versions[0])"
    $options = @('build', 'TrueBIM.Structures.sln', '-c', 'Release', '-t:Rebuild', '-m:1',
        '--disable-build-servers', '-v:minimal', "-p:RevitYear=$RevitYear",
        "-p:RevitApiPath=$($api.RevitAPI)", "-p:RevitApiUIPath=$($api.RevitAPIUI)",
        '-p:IntegrationProbe=false', '-p:TestRollback=false')
    if ($OfflinePackages) {
        $options += @("-p:RestoreSources=$source", '-p:NuGetAudit=false')
    }
    & dotnet @options
    if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }

    & '.\tests\Geometry\bin\Release\net48\Geometry.exe'
    if ($LASTEXITCODE -ne 0) { throw 'Geometry tests failed.' }
    & '.\tests\Slabs.Tests\bin\Release\net48\Slabs.Tests.exe'
    if ($LASTEXITCODE -ne 0) { throw 'Slab tests failed.' }
    & '.\tests\Integration\Test-Changes.ps1'
    & '.\tests\Integration\SheetsRegression.ps1'
    & '.\tests\Integration\TeamChecks.ps1'
    & '.\tests\Integration\JournalChecks.ps1'
    if ($TestUI) {
        & '.\tests\Preview.Tests\bin\Release\net48\Preview.Tests.exe' 'artifacts'
        if ($LASTEXITCODE -ne 0) { throw 'WPF checks failed.' }
    }

    $output = Join-Path $PSScriptRoot 'src\TrueBIM.Structures.Revit\bin\Release'
    if ($RevitYear -eq '2022') { $output = Join-Path $output 'Revit2022' }
    $bin = Join-Path $output 'net48'
    if ($TestUI) {
        & '.\tests\Integration\ColdWindowChecks.ps1' -Bin $bin -RevitDir $RevitDir -RevitYear $RevitYear
    }
    $pdf = Join-Path $bin 'TrueBIM.Structures.Pdf.exe'
    Copy-Item -LiteralPath 'src\TrueBIM.Structures.Pdf\bin\Release\net48\TrueBIM.Structures.Pdf.exe' -Destination $pdf -Force
    $check = Start-Process -FilePath $pdf -ArgumentList '--test' -PassThru -WindowStyle Hidden -Wait
    if ($check.ExitCode -ne 0) { throw 'PDF replacement test failed.' }
    if ($TestUI) {
        $check = Start-Process -FilePath $pdf -ArgumentList '--check-window' -PassThru -WindowStyle Hidden -Wait
        if ($check.ExitCode -ne 0) { throw 'PDF window test failed.' }
    }
    Write-Host "PASS  Standalone PDF page update and original preservation"
    if ($Destination) {
        New-Item -ItemType Directory -Force -Path $Destination | Out-Null
        foreach ($part in 'Core.dll','Slabs.dll','UI.dll',"Revit$RevitYear.dll",'Pdf.exe') {
            $name = "TrueBIM.Structures.$part"
            Copy-Item -LiteralPath (Join-Path $bin $name) -Destination $Destination -Force
        }
        Copy-Item -LiteralPath 'docs\third-party.md','module.json' -Destination $Destination -Force
    }
}
finally { Pop-Location }
