#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$RevitDir,
    [string]$OfflinePackages,
    [switch]$TestUI,
    [switch]$TestInstaller,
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
    $options = @('build', 'KR.Rebar.sln', '-c', 'Release', '-t:Rebuild', '-m:1',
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

    $output = Join-Path $PSScriptRoot 'src\KR.Rebar.Revit2024\bin\Release'
    if ($RevitYear -eq '2022') { $output = Join-Path $output 'Revit2022' }
    $bin = Join-Path $output 'net48'
    if ($TestUI -and $RevitYear -eq '2024') {
        & '.\tests\Integration\ColdWindowChecks.ps1' -Bin $bin -RevitDir $RevitDir
    }
    $pdf = Join-Path $bin 'KR.Rebar.Pdf.exe'
    Copy-Item -LiteralPath 'src\KR.Rebar.Pdf\bin\Release\net48\KR.Rebar.Pdf.exe' -Destination $pdf -Force
    $check = Start-Process -FilePath $pdf -ArgumentList '--test' -PassThru -WindowStyle Hidden -Wait
    if ($check.ExitCode -ne 0) { throw 'PDF replacement test failed.' }
    if ($TestUI) {
        $check = Start-Process -FilePath $pdf -ArgumentList '--check-window' -PassThru -WindowStyle Hidden -Wait
        if ($check.ExitCode -ne 0) { throw 'PDF window test failed.' }
    }
    Write-Host "PASS  Standalone PDF page update and original preservation"
    if ($TestInstaller) {
        & '.\deploy\Test-KRRebar.ps1' -PayloadDirectory $bin -RevitYear $RevitYear
    }
    $files = [ordered]@{
        'Manage-KRRebar.ps1' = 'deploy\Manage-KRRebar.ps1'
        'README.md' = 'README.md'
        'docs/core-tests.md' = 'docs\core-tests.md'
        'docs/geometry.md' = 'docs\geometry.md'
        'docs/storage.md' = 'docs\storage.md'
        'docs/verification.md' = 'docs\verification.md'
        'docs/sheets.md' = 'docs\sheets.md'
        'docs/team.md' = 'docs\team.md'
        'docs/vertical.md' = 'docs\vertical.md'
        'docs/area.md' = 'docs\area.md'
        'docs/isofields.md' = 'docs\isofields.md'
        'docs/iso-comparison.md' = 'docs\iso-comparison.md'
        'docs/iso-wall-match.md' = 'docs\iso-wall-match.md'
        'docs/wall-details.md' = 'docs\wall-details.md'
        'docs/openings.md' = 'docs\openings.md'
        'examples/As-5400x3800.csv' = 'examples\As-5400x3800.csv'
        'examples/As-local-6000x4000.csv' = 'examples\As-local-6000x4000.csv'
        'examples/As-demo.asp' = 'examples\As-demo.asp'
        'examples/As-demo-report.csv' = 'examples\As-demo-report.csv'
        'docs/reference.md' = 'docs\reference.md'
        'docs/third-party.md' = 'docs\third-party.md'
        'payload/KR.Rebar.Pdf.exe' = $pdf
        'tests/Integration/README.md' = 'tests\Integration\README.md'
        'tests/Integration/Test-ActiveJournal.ps1' = 'tests\Integration\Test-ActiveJournal.ps1'
    }
    $guide = @(Get-ChildItem -LiteralPath '.\deploy' -File -Filter '*.md')
    if ($guide.Count -ne 1) { throw 'Expected one installation guide.' }
    $files['deploy/' + $guide[0].Name] = $guide[0].FullName
    foreach ($name in @('Core','Slabs','UI',"Revit$RevitYear")) {
        $dll = "KR.Rebar.$name.dll"
        $path = Join-Path $bin $dll
        $assembly = [Reflection.AssemblyName]::GetAssemblyName($path)
        if ($assembly.Name + '.dll' -ne $dll) { throw "Wrong assembly: $dll" }
        $files["payload/$dll"] = $path
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    Add-Type -AssemblyName System.IO.Compression
    $artifacts = Join-Path $PSScriptRoot 'artifacts'
    [void][IO.Directory]::CreateDirectory($artifacts)
    $target = Join-Path $artifacts "KR.Rebar-Revit$RevitYear.zip"
    foreach ($path in $files.Values) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing file: $path" }
    }
    $temp = Join-Path $artifacts ([Guid]::NewGuid().ToString('N') + '.tmp')
    $archive = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create, [Text.Encoding]::UTF8)
    try {
        foreach ($pair in $files.GetEnumerator()) {
            $source = (Resolve-Path -LiteralPath $pair.Value).Path
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $source, $pair.Key)
        }
    } finally { $archive.Dispose() }
    if ([IO.File]::Exists($target)) { [IO.File]::Replace($temp, $target, [System.Management.Automation.Language.NullString]::Value) }
    else { [IO.File]::Move($temp, $target) }
    $hash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
    [IO.File]::WriteAllText("$target.sha256", "$hash  KR.Rebar-Revit$RevitYear.zip", [Text.Encoding]::ASCII)
    Write-Host "Package $target"
    Write-Host "SHA256 $hash"
} finally { Pop-Location }
