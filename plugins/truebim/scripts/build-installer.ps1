param(
    [ValidateSet("Debug", "Release")]
    [string] $Configuration = "Release",

    [string] $InnoCompilerPath = "",

    [switch] $SkipInstaller,

    [switch] $AllowMissingRevitApi,

    [string] $Revit2026ApiRoot = "",

    [string] $DotNet10Path = "",

    [hashtable] $RevitApiRoots = @{}
)

$ErrorActionPreference = "Stop"

$revitYears = @("2019", "2020", "2021", "2022", "2023", "2024", "2025", "2026", "2027")
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$repoRootPath = [System.IO.Path]::GetFullPath([string] $repoRoot)
$trueBimRoot = Join-Path $repoRootPath "plugins\truebim"
$projectPath = Join-Path $trueBimRoot "src\TrueBIM.App\TrueBIM.App.csproj"
$distRoot = Join-Path $repoRootPath "dist"
$distRevitRoot = Join-Path $distRoot "revit"
$distInstallerRoot = Join-Path $distRoot "installer"
$buildTempRoot = Join-Path $trueBimRoot "obj\installer-build"
$installerScriptPath = Join-Path $trueBimRoot "installer\TrueBIM.iss"
$defaultInstallRoot = Join-Path $env:APPDATA "TrueBIM"

[xml] $releaseProperties = Get-Content -LiteralPath (Join-Path $trueBimRoot 'Version.props') -Raw
$releaseVersion = [string] $releaseProperties.Project.PropertyGroup.Version
$installerVersionMatch = [regex]::Match((Get-Content -LiteralPath $installerScriptPath -Raw), '#define AppVersion "([^"]+)"')
if (-not $installerVersionMatch.Success -or $installerVersionMatch.Groups[1].Value -ne $releaseVersion) {
    throw 'Version.props and TrueBIM.iss must declare the same release version.'
}

. (Join-Path $PSScriptRoot "resolve-dotnet-sdk.ps1")
$dotnetPath = Resolve-DotNetSdk

function Assert-ChildPath {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Parent,

        [Parameter(Mandatory = $true)]
        [string] $Child
    )

    $parentPath = [System.IO.Path]::GetFullPath($Parent).TrimEnd('\')
    $childPath = [System.IO.Path]::GetFullPath($Child).TrimEnd('\')
    if (-not $childPath.StartsWith($parentPath + "\", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to operate on '$childPath' because it is outside '$parentPath'."
    }
}

function Remove-DirectorySafe {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path
    )

    Assert-ChildPath -Parent $repoRootPath -Child $Path
    if (Test-Path -LiteralPath $Path) {
        Remove-Item -LiteralPath $Path -Recurse -Force
    }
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

function Resolve-InnoCompiler {
    param(
        [string] $RequestedPath
    )

    if (-not [string]::IsNullOrWhiteSpace($RequestedPath)) {
        if (Test-Path -LiteralPath $RequestedPath) {
            return $RequestedPath
        }

        throw "Inno Setup compiler was not found at '$RequestedPath'."
    }

    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles} "Inno Setup 6\ISCC.exe")
    )

    $command = Get-Command iscc -ErrorAction SilentlyContinue
    if ($command) {
        $candidates += $command.Source
    }

    foreach ($candidate in ($candidates | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique)) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }

    throw "Inno Setup compiler was not found. Install Inno Setup 6 or pass -InnoCompilerPath."
}

function Build-KrRebar {
    param([string] $Year, [string] $ApiRoot, [string] $Destination)

    # Use the same release build, tests and file selection as the standalone product.
    $krRoot = Join-Path $repoRootPath 'plugins\KR.Rebar'
    $oldPath = $env:PATH
    try {
        $env:PATH = (Split-Path -Parent $dotnetPath) + ';' + $oldPath
        & (Join-Path $krRoot 'build.ps1') -RevitYear $Year -RevitDir $ApiRoot
    } finally { $env:PATH = $oldPath }
    $archive = Join-Path $krRoot "artifacts\KR.Rebar-Revit$Year.zip"
    [xml] $props = Get-Content -LiteralPath (Join-Path $krRoot 'Directory.Build.props') -Raw
    $version = [version] "$($props.Project.PropertyGroup.Version).0"
    $files = @('KR.Rebar.Core.dll', 'KR.Rebar.Slabs.dll', 'KR.Rebar.UI.dll', "KR.Rebar.Revit$Year.dll", 'KR.Rebar.Pdf.exe')
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($name in $files) {
            $path = Join-Path $Destination $name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("payload/$name"), $path)
            $identity = [Reflection.AssemblyName]::GetAssemblyName($path)
            if ($identity.Version -ne $version -or $identity.Name -ne [IO.Path]::GetFileNameWithoutExtension($name)) {
                throw "Unexpected KR.Rebar binary for Revit $Year at '$path'."
            }
        }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('docs/third-party.md'), (Join-Path $Destination 'third-party.md'))
    } finally { $zip.Dispose() }
}

function New-AddinManifest {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path,

        [Parameter(Mandatory = $true)]
        [string] $AssemblyPath,

        [string] $KrAssemblyPath
    )

    $AssemblyPath = [Security.SecurityElement]::Escape($AssemblyPath)
    $krEntry = ''
    if ($KrAssemblyPath) {
        # Both Revit adapters use this namespace and the same application-owned storage.
        $krEntry = @"
  <AddIn Type="Application">
    <Name>KR.Rebar</Name>
    <Assembly>$([Security.SecurityElement]::Escape($KrAssemblyPath))</Assembly>
    <AddInId>33A29403-6FBC-4A92-A616-BD7C48DB46AB</AddInId>
    <FullClassName>KR.Rebar.Revit2024.App</FullClassName>
    <VendorId>KRBR</VendorId>
    <VendorDescription>KR.Rebar</VendorDescription>
  </AddIn>
"@
    }
    $manifest = @"
<?xml version="1.0" encoding="utf-8" standalone="no"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>TrueBIM</Name>
    <Assembly>$AssemblyPath</Assembly>
    <AddInId>8F8E8CC7-D3C9-49BA-8F40-AD0F2F8D32F7</AddInId>
    <FullClassName>TrueBIM.App.App</FullClassName>
    <VendorId>TRBM</VendorId>
    <VendorDescription>TrueBIM</VendorDescription>
  </AddIn>
$krEntry
</RevitAddIns>
"@

    Set-Content -LiteralPath $Path -Value $manifest -Encoding UTF8
}

function Copy-DirectoryContents {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Source,

        [Parameter(Mandatory = $true)]
        [string] $Destination
    )

    if (-not (Test-Path -LiteralPath $Source)) {
        throw "Source directory was not found: '$Source'."
    }

    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    Copy-Item -Path (Join-Path $Source "*") -Destination $Destination -Recurse -Force
}

function Assert-Manifest {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path,

        [Parameter(Mandatory = $true)]
        [string] $Year
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "Missing add-in manifest for Revit $Year at '$Path'."
    }

    [xml] $manifest = Get-Content -LiteralPath $Path
    $assemblyPath = [string] $manifest.SelectSingleNode('/RevitAddIns/AddIn[Name="TrueBIM"]/Assembly').InnerText
    $kr = $manifest.SelectNodes('/RevitAddIns/AddIn[Name="KR.Rebar"]')
    if ($kr.Count -ne [int]($Year -in '2022','2024') -or
        ($kr.Count -and !$kr[0].Assembly.EndsWith("\$Year\Modules\KR.Rebar\KR.Rebar.Revit$Year.dll"))) {
        throw "Unexpected KR.Rebar registration in '$Path'."
    }
    if ([string]::IsNullOrWhiteSpace($assemblyPath)) {
        throw "Manifest '$Path' does not contain an Assembly path."
    }

    if ($assemblyPath.IndexOf("\$Year\", [System.StringComparison]::OrdinalIgnoreCase) -lt 0) {
        throw "Manifest '$Path' points to '$assemblyPath', which does not contain the Revit year '$Year'."
    }

    if (-not $assemblyPath.EndsWith("\TrueBIM.App.dll", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Manifest '$Path' points to '$assemblyPath', not to TrueBIM.App.dll."
    }
}

function Assert-NoRevitApiPayload {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path
    )

    $copiedRevitApi = Get-ChildItem -LiteralPath $Path -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -in @("RevitAPI.dll", "RevitAPIUI.dll") }
    if ($copiedRevitApi) {
        $names = ($copiedRevitApi | ForEach-Object { $_.FullName }) -join ", "
        throw "Revit API assemblies must not be copied into installer payload: $names"
    }
}

function Assert-ModuleSupportsYear {
    param(
        [Parameter(Mandatory = $true)]
        [string] $ModuleDirectory,

        [Parameter(Mandatory = $true)]
        [string] $Year
    )

    $manifestPath = Join-Path $ModuleDirectory "module.json"
    if (-not (Test-Path -LiteralPath $manifestPath)) {
        throw "Module manifest was not found at '$manifestPath'."
    }

    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($null -eq $manifest.revitVersions -or $manifest.revitVersions -notcontains $Year) {
        throw "Module '$($manifest.id)' does not declare support for Revit $Year in '$manifestPath'."
    }
}

# Rebuild only installer payloads; keep reports, standalone packages and older installers.
Remove-DirectorySafe -Path $distRevitRoot
Remove-DirectorySafe -Path $buildTempRoot
New-Item -ItemType Directory -Path $distRevitRoot -Force | Out-Null
New-Item -ItemType Directory -Path $distInstallerRoot -Force | Out-Null

$updaterOutput = Join-Path $buildTempRoot 'updater'
& $dotnetPath build (Join-Path $trueBimRoot 'src\TrueBIM.Updater\TrueBIM.Updater.csproj') --configuration $Configuration --nologo --verbosity:minimal --output $updaterOutput
if ($LASTEXITCODE -ne 0) { throw 'Updater build failed.' }
if (-not (Test-Path -LiteralPath (Join-Path $updaterOutput 'TrueBIM.Updater.exe'))) { throw 'Updater output is missing.' }

$results = New-Object System.Collections.Generic.List[object]
$skipped = New-Object System.Collections.Generic.List[string]

foreach ($year in $revitYears) {
    $framework = if ($year -eq "2027") { "net10.0-windows" } elseif ($year -in @("2025", "2026")) { "net8.0-windows" } else { "net48" }
    $revitApiRoot = if ($RevitApiRoots.ContainsKey($year)) {
        [System.IO.Path]::GetFullPath([string]$RevitApiRoots[$year])
    }
    elseif ($year -eq "2026" -and -not [string]::IsNullOrWhiteSpace($Revit2026ApiRoot)) {
        [System.IO.Path]::GetFullPath($Revit2026ApiRoot)
    }
    else {
        Join-Path ${env:ProgramFiles} "Autodesk\Revit $year"
    }
    $apiPath = Join-Path $revitApiRoot "RevitAPI.dll"
    $apiUiPath = Join-Path $revitApiRoot "RevitAPIUI.dll"

    if (-not (Test-Path -LiteralPath $apiPath) -or -not (Test-Path -LiteralPath $apiUiPath)) {
        if ($AllowMissingRevitApi) {
            $skipped.Add($year) | Out-Null
            $results.Add([pscustomobject]@{
                    RevitVersion = $year
                    Framework = $framework
                    Dll = $false
                    Manifest = $false
                    RevitInstalled = Test-RevitInstalled -Year $year
                    Result = "Skipped: Revit API assemblies were not found"
                }) | Out-Null
            continue
        }

        throw "Revit API assemblies were not found for Revit $year under '$revitApiRoot'."
    }

    foreach ($reference in @($apiPath, $apiUiPath)) {
        if ([Reflection.AssemblyName]::GetAssemblyName($reference).Version.Major -ne ([int]$year - 2000)) {
            throw "Revit API version does not match target $year : $reference"
        }
    }

    $tempOutputDir = Join-Path $buildTempRoot "$year\bin"
    $tempObjDir = Join-Path $buildTempRoot "$year\obj"
    New-Item -ItemType Directory -Path $tempOutputDir -Force | Out-Null
    New-Item -ItemType Directory -Path $tempObjDir -Force | Out-Null

    $buildSdk = $dotnetPath
    $extensionArguments = @()
    $sdkLocationPushed = $false
    if ($year -eq '2027') {
        $extensionArguments = @("-p:MSBuildProjectExtensionsPath=$tempObjDir\")
        if ($DotNet10Path) { $buildSdk = [IO.Path]::GetFullPath($DotNet10Path) }
        $sdk10Versions = @(& $buildSdk --list-sdks | Where-Object { $_ -match '^10\.' } | ForEach-Object { ($_ -split ' ')[0] })
        if ($sdk10Versions.Count -eq 0) { throw 'Revit 2027 requires .NET SDK 10. Pass -DotNet10Path with the path to dotnet.exe.' }
        $sdkWork = Join-Path $buildTempRoot 'sdk10'
        New-Item -ItemType Directory -Path $sdkWork -Force | Out-Null
        @{ sdk = @{ version = $sdk10Versions[-1]; rollForward = 'latestPatch' } } | ConvertTo-Json | Set-Content (Join-Path $sdkWork 'global.json')
        Push-Location -LiteralPath $sdkWork
        $sdkLocationPushed = $true
    }
    try {
    & $buildSdk build $projectPath `
        @extensionArguments `
        --configuration $Configuration `
        --framework $framework `
        --nologo `
        --verbosity:minimal `
        -m:1 `
        -nodeReuse:false `
        "-p:UseSharedCompilation=false" `
        "-p:RevitVersion=$year" `
        "-p:RevitApiRoot=$revitApiRoot" `
        "-p:OutputPath=$tempOutputDir\" `
        "-p:IntermediateOutputPath=$tempObjDir\"
    if ($LASTEXITCODE -ne 0) {
        throw "Build failed for Revit $year ($framework)."
    }
    }
    finally { if ($sdkLocationPushed) { Pop-Location } }

    $appAssembly = Join-Path $tempOutputDir "TrueBIM.App.dll"
    if (-not (Test-Path -LiteralPath $appAssembly)) {
        throw "Build output was not found for Revit $year at '$appAssembly'."
    }

    $distYearRoot = Join-Path $distRevitRoot $year
    New-Item -ItemType Directory -Path $distYearRoot -Force | Out-Null
    Copy-Item -Path (Join-Path $tempOutputDir "*") -Destination $distYearRoot -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $updaterOutput 'TrueBIM.Updater.exe') -Destination $distYearRoot
    if (Test-Path -LiteralPath (Join-Path $updaterOutput 'TrueBIM.Updater.exe.config')) {
        Copy-Item -LiteralPath (Join-Path $updaterOutput 'TrueBIM.Updater.exe.config') -Destination $distYearRoot
    }

    $printModuleRoot = Join-Path $trueBimRoot "modules\print"
    $sheetNumberingModuleRoot = Join-Path $trueBimRoot "modules\sheet-numbering"
    $scheduleColumnCollapseModuleRoot = Join-Path $trueBimRoot "modules\schedule-column-collapse"
    Assert-ModuleSupportsYear -ModuleDirectory $printModuleRoot -Year $year
    Assert-ModuleSupportsYear -ModuleDirectory $sheetNumberingModuleRoot -Year $year
    Assert-ModuleSupportsYear -ModuleDirectory $scheduleColumnCollapseModuleRoot -Year $year
    Copy-DirectoryContents -Source $printModuleRoot -Destination (Join-Path $distYearRoot "Modules\Print")
    Copy-DirectoryContents -Source $sheetNumberingModuleRoot -Destination (Join-Path $distYearRoot "Modules\SheetNumbering")
    Copy-DirectoryContents -Source $scheduleColumnCollapseModuleRoot -Destination (Join-Path $distYearRoot "Modules\ScheduleColumnCollapse")
    Copy-DirectoryContents -Source (Join-Path $trueBimRoot "assets\icons") -Destination (Join-Path $distYearRoot "Assets\icons")

    $docsDir = Join-Path $distYearRoot "Docs"
    New-Item -ItemType Directory -Path $docsDir -Force | Out-Null
    Copy-Item -Path (Join-Path $trueBimRoot "README.md") -Destination $docsDir -Force
    Copy-Item -Path (Join-Path $trueBimRoot "docs\*.md") -Destination $docsDir -Force
    Copy-Item -Path (Join-Path $trueBimRoot "installer\README.md") -Destination (Join-Path $docsDir "installer-README.md") -Force
    $docsAssetsDir = Join-Path $trueBimRoot "docs\assets"
    if (Test-Path -LiteralPath $docsAssetsDir) {
        Copy-DirectoryContents -Source $docsAssetsDir -Destination (Join-Path $docsDir "assets")
    }

    $manifestPath = Join-Path $distYearRoot "TrueBIM.addin"
    $defaultAssemblyPath = Join-Path (Join-Path $defaultInstallRoot $year) "TrueBIM.App.dll"
    $krAssembly = ''
    if ($year -in '2022','2024') {
        Build-KrRebar -Year $year -ApiRoot $revitApiRoot -Destination (Join-Path $distYearRoot 'Modules\KR.Rebar')
        $krAssembly = Join-Path $defaultInstallRoot "$year\Modules\KR.Rebar\KR.Rebar.Revit$year.dll"
    }
    New-AddinManifest -Path $manifestPath -AssemblyPath $defaultAssemblyPath -KrAssemblyPath $krAssembly

    Assert-Manifest -Path $manifestPath -Year $year
    Assert-NoRevitApiPayload -Path $distYearRoot

    $results.Add([pscustomobject]@{
            RevitVersion = $year
            Framework = $framework
            Dll = Test-Path -LiteralPath (Join-Path $distYearRoot "TrueBIM.App.dll")
            Manifest = Test-Path -LiteralPath $manifestPath
            RevitInstalled = Test-RevitInstalled -Year $year
            Result = "Ready"
        }) | Out-Null
}

if ($skipped.Count -eq $revitYears.Count) {
    throw "Installer compilation requires at least one Revit-version payload."
}

if ($skipped.Count -gt 0 -and -not $SkipInstaller) {
    Write-Warning "These Revit versions were not built and will be excluded from the installer: $($skipped -join ', ')."
}

if (-not $SkipInstaller) {
    $innoPath = Resolve-InnoCompiler -RequestedPath $InnoCompilerPath
    $innoArguments = @()
    foreach ($year in $skipped) {
        $innoArguments += "/DExcludeRevit$year=1"
    }

    $innoArguments += $installerScriptPath
    Push-Location -LiteralPath (Split-Path -Parent $installerScriptPath)
    try {
        & $innoPath @innoArguments
        if ($LASTEXITCODE -ne 0) {
            throw "Inno Setup compiler failed."
        }
    }
    finally {
        Pop-Location
    }
}

$reportPath = Join-Path $distRoot "build-report.json"
$results | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $reportPath -Encoding UTF8

Write-Host ""
Write-Host "TrueBIM multi-version package report:"
$results | Format-Table -AutoSize
Write-Host "dist/revit: $distRevitRoot"
Write-Host "dist/installer: $distInstallerRoot"
Write-Host "Report: $reportPath"
