#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SourcePath,
    [Parameter(Mandatory)][ValidateRange(2021, 2026)][int]$Year,
    [ValidateRange(30, 3600)][int]$TimeoutSeconds = 420,
    [switch]$Refresh
)
$ErrorActionPreference = 'Stop'
$source = Get-Item -LiteralPath $SourcePath
if ($source.Extension -notin '.rte', '.rvt', '.rfa') { throw 'Expected an RTE, RVT or RFA file.' }
$hash = (Get-FileHash -LiteralPath $source.FullName).Hash
$cache = Join-Path $env:LOCALAPPDATA 'TrueBIM\Standards\surveys'
if (!$Refresh -and (Test-Path -LiteralPath $cache)) {
    foreach ($meta in (Get-ChildItem -Path "$cache\*\source.json" | Sort-Object LastWriteTime -Descending)) {
        try {
            $info = Get-Content -LiteralPath $meta.FullName -Raw | ConvertFrom-Json
            if ($info.Hash -ne $hash -or $info.Year -ne $Year -or $info.Source -ne $source.FullName) { continue }
            $json = Join-Path $meta.DirectoryName 'survey.json'
            $report = Get-Content -LiteralPath $json -Raw | ConvertFrom-Json
            if ($report.Schema -eq 1 -and $report.Revit -eq "$Year" -and !$report.Gaps.Count) { return $json }
        } catch { Write-Verbose $_.Exception.Message }
    }
}
$exe = Join-Path $env:ProgramFiles "Autodesk\Revit $Year\Revit.exe"
if (!(Test-Path -LiteralPath $exe)) { throw "Missing $exe" }
if (Get-Process -Name Revit -ErrorAction SilentlyContinue | Where-Object Path -EQ $exe) {
    throw "Revit $Year is running. Use an existing survey or a separate test profile."
}
. "$PSScriptRoot\..\..\plugins\truebim\scripts\resolve-dotnet-sdk.ps1"
$project = Join-Path $PSScriptRoot RevitSurvey
& (Resolve-DotNetSdk) build $project -c Release -p:RevitYear=$Year -v:q | Out-Host
if ($LASTEXITCODE) { throw 'Survey build failed.' }
$tfm = if ($Year -lt 2025) { 'net48' } else { 'net8.0-windows' }
$dll = Join-Path $project "bin\Release\$Year\$tfm\TrueBIM.RevitSurvey.dll"
$runId = [guid]::NewGuid().ToString()
$run = Join-Path $cache $runId
$folder = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$Year"
New-Item -ItemType Directory -Path $folder,$run -Force | Out-Null
$manifest = Join-Path $folder "TrueBIM.Survey.$runId.addin"
$copy = Join-Path $run ("copy" + $source.Extension)
$original = $env:TRUEBIM_SURVEY_RUN
try {
    Copy-Item -LiteralPath $source.FullName -Destination $copy
    if ((Get-FileHash -LiteralPath $copy).Hash -ne $hash) { throw 'Input changed during copy.' }
    $assembly = [Security.SecurityElement]::Escape($dll)
    [IO.File]::WriteAllText($manifest, @"
<RevitAddIns><AddIn Type="Application">
<Name>TrueBIM Survey</Name><Assembly>$assembly</Assembly><AddInId>$runId</AddInId>
<FullClassName>TrueBIM.RevitSurvey.Survey</FullClassName><VendorId>TRBM</VendorId>
<AllowLoadingIntoExistingSession>No</AllowLoadingIntoExistingSession>
</AddIn></RevitAddIns>
"@)
    $env:TRUEBIM_SURVEY_RUN = $run
    $process = Start-Process -FilePath $exe -ArgumentList '/nosplash' -WindowStyle Hidden -PassThru
    $env:TRUEBIM_SURVEY_RUN = $original
    Write-Host "Revit $Year PID $($process.Id) | $run"
    $end = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while (!(Test-Path -LiteralPath "$run\done")) {
        if (Test-Path -LiteralPath "$run\failed") { throw (Get-Content "$run\failed" -Encoding UTF8 -Raw) }
        if ($process.HasExited -or [DateTime]::UtcNow -gt $end) {
            throw "Survey did not finish. Check Revit startup dialogs and journal for PID $($process.Id)."
        }
        Start-Sleep -Milliseconds 600
    }
    $report = Get-Content -LiteralPath "$run\survey.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($report.Revit -ne "$Year" -or $report.Schema -ne 1) { throw 'Invalid survey.' }
    $info = [ordered]@{ Source = $source.FullName; Hash = $hash; Year = $Year; CapturedUtc = [DateTime]::UtcNow.ToString('o') }
    $info | ConvertTo-Json | Set-Content -LiteralPath "$run\source.json" -Encoding UTF8
    if ($report.Gaps.Count) { Write-Warning "$($report.Gaps.Count) incomplete items. Inspect Gaps." }
    Write-Output "$run\survey.json"
}
finally {
    $env:TRUEBIM_SURVEY_RUN = $original
    if (Test-Path -LiteralPath $manifest) { Remove-Item -LiteralPath $manifest }
    if (Test-Path -LiteralPath $copy) { Remove-Item -LiteralPath $copy -Force -ErrorAction Continue }
    if ((Get-FileHash -LiteralPath $source.FullName).Hash -ne $hash) { throw 'Source hash changed. Discard survey.' }
}
