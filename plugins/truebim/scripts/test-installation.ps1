param(
    [string[]] $Years = @("2019", "2020", "2021", "2022", "2023", "2024", "2025", "2026"),

    [string] $InstallRoot = "",

    [string] $AddinsRoot = "",

    [string[]] $SmokeTestedYears = @(),

    [string] $ReportPath = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($InstallRoot)) {
    $InstallRoot = Join-Path $env:APPDATA "TrueBIM"
}

if ([string]::IsNullOrWhiteSpace($AddinsRoot)) {
    $AddinsRoot = Join-Path $env:APPDATA "Autodesk\Revit\Addins"
}

if ([string]::IsNullOrWhiteSpace($ReportPath)) {
    $repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
    $reportDir = Join-Path ([string] $repoRoot) "dist"
    New-Item -ItemType Directory -Path $reportDir -Force | Out-Null
    $ReportPath = Join-Path $reportDir "installation-report.json"
}

function Test-RevitInstalled {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Year
    )

    $installRoot = Join-Path ${env:ProgramFiles} "Autodesk\Revit $Year"
    $revitExe = Join-Path $installRoot "Revit.exe"
    $userAddinRoot = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$Year"
    $machineAddinRoot = Join-Path ${env:ProgramData} "Autodesk\Revit\Addins\$Year"

    return (Test-Path -LiteralPath $revitExe) -or (Test-Path -LiteralPath $userAddinRoot) -or (Test-Path -LiteralPath $machineAddinRoot)
}

$report = foreach ($year in $Years) {
    $versionInstallRoot = Join-Path $InstallRoot $year
    $expectedDllPath = Join-Path $versionInstallRoot "TrueBIM.App.dll"
    $manifestPath = Join-Path (Join-Path $AddinsRoot $year) "TrueBIM.addin"
    $manifestInstalled = Test-Path -LiteralPath $manifestPath
    $xmlValid = $false
    $assemblyPath = ""
    $assemblyFound = $false
    $krRegistered = $false
    $krValid = $true
    $manifestPathEncodingValid = $false
    $errorMessage = ""

    if ($manifestInstalled) {
        try {
            [xml] $manifest = Get-Content -LiteralPath $manifestPath
            $assemblyPath = [string] $manifest.SelectSingleNode('/RevitAddIns/AddIn[Name="TrueBIM"]/Assembly').InnerText
            $manifestPathEncodingValid = -not (
                [string]::IsNullOrWhiteSpace($assemblyPath) -or
                $assemblyPath.Contains([string] [char] 0xFFFD) -or
                $assemblyPath.Contains("?")
            )
            $xmlValid = $manifestPathEncodingValid
            $assemblyFound = $xmlValid -and (Test-Path -LiteralPath $assemblyPath)
            $krDir = Join-Path $versionInstallRoot 'Modules\Structures'
            $krRegistered = $manifest.SelectNodes('/RevitAddIns/AddIn').Count -ne 1
            $krValid = !$krRegistered -and !(Test-Path -LiteralPath "$versionInstallRoot\Modules\KR.Rebar") -and
                ((Test-Path -LiteralPath $krDir) -eq ($year -in '2022','2024'))
            if ($krValid -and $year -in '2022','2024') {
                $version = [Reflection.AssemblyName]::GetAssemblyName($expectedDllPath).Version
                foreach ($name in 'Core.dll','UI.dll','Slabs.dll',"Revit$year.dll",'Pdf.exe') {
                    $binary = [Reflection.AssemblyName]::GetAssemblyName("$krDir\TrueBIM.Structures.$name")
                    if ($binary.Version -ne $version -or $binary.Name -cne [IO.Path]::GetFileNameWithoutExtension("TrueBIM.Structures.$name")) { $krValid = $false }
                }
            }
        }
        catch {
            $krValid = $false
            $errorMessage = $_.Exception.Message
        }
    }

    $payloadDllFound = Test-Path -LiteralPath $expectedDllPath
    $depsPath = Join-Path $versionInstallRoot "TrueBIM.App.deps.json"
    $runtimeConfigPath = Join-Path $versionInstallRoot "TrueBIM.App.runtimeconfig.json"
    $isoFieldGuidePath = Join-Path $versionInstallRoot "Docs\isofield-rebar-workflow-guide.md"
    $isoFieldGuideIconPath = Join-Path $versionInstallRoot "Docs\assets\isofield-rebar-workflow-card.svg"
    $isoFieldWindowGuidePath = Join-Path $versionInstallRoot "Docs\assets\isofield-rebar-window-guide.svg"
    $isoFieldExampleFlowPath = Join-Path $versionInstallRoot "Docs\assets\isofield-rebar-example-flow.svg"
    $isoFieldProjectMapsPath = Join-Path $versionInstallRoot "Docs\assets\isofield-rebar-project-maps.svg"
    $isoFieldThreePointsPath = Join-Path $versionInstallRoot "Docs\assets\isofield-rebar-three-points.svg"
    $depsFound = Test-Path -LiteralPath $depsPath
    $runtimeConfigFound = Test-Path -LiteralPath $runtimeConfigPath
    $isoFieldGuideFound = Test-Path -LiteralPath $isoFieldGuidePath
    $isoFieldGuideIconFound = Test-Path -LiteralPath $isoFieldGuideIconPath
    $isoFieldWindowGuideFound = Test-Path -LiteralPath $isoFieldWindowGuidePath
    $isoFieldExampleFlowFound = Test-Path -LiteralPath $isoFieldExampleFlowPath
    $isoFieldProjectMapsFound = Test-Path -LiteralPath $isoFieldProjectMapsPath
    $isoFieldThreePointsFound = Test-Path -LiteralPath $isoFieldThreePointsPath
    $isoFieldGuideAssetsFound = $isoFieldGuideIconFound `
        -and $isoFieldWindowGuideFound `
        -and $isoFieldExampleFlowFound `
        -and $isoFieldProjectMapsFound `
        -and $isoFieldThreePointsFound
    $net8PayloadOk = $year -notin @("2025", "2026") -or $depsFound
    $smokeTested = $SmokeTestedYears -contains $year
    $successful = $manifestInstalled -and $xmlValid -and $assemblyFound -and $payloadDllFound -and $net8PayloadOk -and $isoFieldGuideFound -and $isoFieldGuideAssetsFound -and $krValid

    [pscustomobject]@{
        RevitVersion = $year
        RevitInstalledOnPc = Test-RevitInstalled -Year $year
        InstallRoot = $versionInstallRoot
        PayloadDllFound = $payloadDllFound
        ManifestPath = $manifestPath
        ManifestInstalled = $manifestInstalled
        XmlValid = $xmlValid
        ManifestPathEncodingValid = $manifestPathEncodingValid
        AssemblyPath = $assemblyPath
        AssemblyFound = $assemblyFound
        StructuresValid = $krValid
        Net8DepsFound = if ($year -in @("2025", "2026")) { $depsFound } else { $null }
        Net8RuntimeConfigFound = if ($year -in @("2025", "2026")) { $runtimeConfigFound } else { $null }
        IsoFieldGuideFound = $isoFieldGuideFound
        IsoFieldGuideIconFound = $isoFieldGuideIconFound
        IsoFieldWindowGuideFound = $isoFieldWindowGuideFound
        IsoFieldExampleFlowFound = $isoFieldExampleFlowFound
        IsoFieldProjectMapsFound = $isoFieldProjectMapsFound
        IsoFieldThreePointsFound = $isoFieldThreePointsFound
        IsoFieldGuideAssetsFound = $isoFieldGuideAssetsFound
        RuntimeSmokeTested = $smokeTested
        SuccessfulFileValidation = $successful
        Error = $errorMessage
    }
}

$report | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $ReportPath -Encoding UTF8

Write-Host "TrueBIM installed file validation:"
$report | Format-Table RevitVersion, RevitInstalledOnPc, PayloadDllFound, ManifestInstalled, XmlValid, ManifestPathEncodingValid, AssemblyFound, IsoFieldGuideFound, IsoFieldGuideAssetsFound, RuntimeSmokeTested, SuccessfulFileValidation -AutoSize
Write-Host "Report: $ReportPath"
Write-Host "Runtime smoke-test is marked only for years passed in -SmokeTestedYears."
