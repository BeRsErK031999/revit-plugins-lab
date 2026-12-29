param(
    [string] $DotNetPath = '',
    [string] $InnoCompilerPath = '',
    [string] $RevitApiRoot = '',
    [string] $InstallerOutput = '',
    [switch] $SkipInstaller,
    [ValidateSet('2019','2020','2021','2022','2023','2024','2025','2026','2027')] [string] $RevitYear = '2024'
)

$ErrorActionPreference = 'Stop'
$pluginRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $pluginRoot '..\..'))

if (-not $DotNetPath) {
    $sdkCandidates = @(
        (Join-Path $repositoryRoot 'tools\.dotnet\dotnet.exe'),
        (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'),
        (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe')
    )
    foreach ($sdkCandidate in $sdkCandidates) {
        if (Test-Path -LiteralPath $sdkCandidate) {
            $sdks = & $sdkCandidate --list-sdks
            if ($LASTEXITCODE -eq 0 -and ($sdks -match '^8\.')) { $DotNetPath = $sdkCandidate; break }
        }
    }
}
if (-not $DotNetPath) { throw 'Install .NET SDK 8 or pass -DotNetPath.' }

if (-not $RevitApiRoot) { $RevitApiRoot = Join-Path $env:ProgramW6432 "Autodesk\Revit $RevitYear" }
$testProject = Join-Path $pluginRoot 'tests\Vernadskogo.Tests\Vernadskogo.Tests.csproj'
& $DotNetPath test $testProject -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Vernadskogo tests failed.' }

$project = Join-Path $pluginRoot 'src\Vernadskogo.App\Vernadskogo.App.csproj'
$payload = Join-Path $repositoryRoot "dist\vernadskogo\$RevitYear"
. (Join-Path $pluginRoot '../Invoke-RevitBuild.ps1')
$work = [IO.Directory]::CreateDirectory((Join-Path $repositoryRoot "dist/vernadskogo/obj/$RevitYear")).FullName
Invoke-RevitBuild $DotNetPath $RevitYear $work @(
    $project, '-c', 'Release', '--nologo', '-o', $payload,
    "-p:RevitApiRoot=$([IO.Path]::GetFullPath($RevitApiRoot))", "-p:RevitYear=$RevitYear",
    "-p:BaseIntermediateOutputPath=$work/"
)
if ($LASTEXITCODE -ne 0) { throw 'Vernadskogo build failed.' }

if (-not $SkipInstaller) {
    if (-not $InnoCompilerPath) {
        $compilerCandidates = @(
            (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
            (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
            (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
        )
        $InnoCompilerPath = $compilerCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
    if (-not $InnoCompilerPath) { throw 'Install Inno Setup 6 or pass -InnoCompilerPath.' }
    if (!$InstallerOutput) { $InstallerOutput = Join-Path $repositoryRoot 'dist/vernadskogo/installer' }
    $InstallerOutput = [IO.Directory]::CreateDirectory($InstallerOutput).FullName
    & $InnoCompilerPath "/O$InstallerOutput" "/DRevitYear=$RevitYear" (Join-Path $pluginRoot 'installer\Vernadskogo.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Vernadskogo installer build failed.' }
    Write-Output (Join-Path $InstallerOutput "Vernadskogo-Revit$RevitYear-Setup.exe")
}
