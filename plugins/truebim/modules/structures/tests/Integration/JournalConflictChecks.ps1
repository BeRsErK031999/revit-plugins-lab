#Requires -Version 5.1
# Synthetic records only. No installed Revit, projects or saved journals required.
$ErrorActionPreference = 'Stop'
$checker = Join-Path $PSScriptRoot 'Compare-JournalConflicts.ps1'
$start = @(
    "'C 01-Jan-2024 10:00:00.000;  started recording journal file"
    "' Build: 20240101_0000(x64)"
    "' Release: 2024.1.1"
    "' 0:< API_SUCCESS { Starting External Application: Revit ProjectBrowser, test }"
)
$plugin = "' 0:< API_SUCCESS { Starting External Application: TrueBIM.Structures, test }"
$header = "' 1:< API_ERROR { : Assembly version conflict in some references in Example.dll assembly"
$one = "'Addin's module First of version 1.0.0.0 conflicts with same preloaded module of version 2.0.0.0"
$two = $one.Replace('First','Second')
$block = @($header, $one, "$two }")
$end = @(
    "'C 01-Jan-2024 10:01:00.000;  <-desktop ExitNativeInstance"
    "'C 01-Jan-2024 10:01:00.001;  finished recording journal file"
)
$baseline = $start + $block + $end
$prefix = $start + $plugin
$sample = $prefix + $block + $end
$count = 0
function Assert-Comparison([string[]]$Lines, [int]$Code, [int]$Added=0, [int]$Removed=0, [string[]]$Control=$baseline) {
    $script:count++
    [IO.File]::WriteAllLines($basePath, $Control)
    [IO.File]::WriteAllLines($testPath, $Lines)
    $result = & $checker -Baseline $basePath -Current $testPath
    if ($LASTEXITCODE -ne $Code -or $result.Passed -ne ($Code -eq 0) -or
        ($Code -ne 2 -and ($result.Added.Count -ne $Added -or $result.Removed.Count -ne $Removed)) -or
        ($result | ConvertTo-Json -Compress) -match 'private-marker|API_ERROR|Addin.s module') {
        throw "Unexpected conflict comparison result in case $count"
    }
}
$testPath = $null
$basePath = [IO.Path]::GetTempFileName()
try {
    $testPath = [IO.Path]::GetTempFileName()
    Assert-Comparison $sample 0
    Assert-Comparison ($prefix + $header + $two + "$one }" + $end) 0
    Assert-Comparison ($prefix + $header + "$one }" + $end) 0 0 1
    Assert-Comparison ($prefix + "  $header" + "   $one" + "      $two }" + $end) 0
    Assert-Comparison ($prefix + $end) 0 0 2
    Assert-Comparison ($prefix + $end) 0 -Control ($start + $end)
    Assert-Comparison ($sample -replace 'Example.dll','Another') 1 2 2
    Assert-Comparison ($sample -replace 'First','Third') 1 1 1
    Assert-Comparison ($sample -replace '1\.0\.0\.0','1.1.0.0') 1 2 2
    Assert-Comparison ($sample -replace '2\.0\.0\.0','2.1.0.0') 1 2 2
    Assert-Comparison ($prefix + $block + $block + $end) 1 2
    Assert-Comparison ($prefix + $header + "$one }" + $header + "$two }" + $end) 1
    Assert-Comparison ($prefix + $block + "' 1:< API_ERROR { private-marker }" + $end) 1
    Assert-Comparison ($prefix + $header + $one + $end) 2
    Assert-Comparison ($prefix + $one + $end) 2
    Assert-Comparison ($prefix + $block) 2
    Assert-Comparison ($prefix + $block + $end[1]) 2
    Assert-Comparison ($sample + $sample) 2
    Assert-Comparison ($sample -replace '20240101','20240202') 2
    Assert-Comparison ($sample -replace '2024\.1\.1','2024.2') 2
    Assert-Comparison ($prefix + 'ExceptionCode=0xc0000005' + $end) 2
    Assert-Comparison $sample 2 -Control $sample
    Assert-Comparison $baseline 2
    Assert-Comparison $sample 2 -Control ($start + $block)
    Assert-Comparison $sample 2 -Control @('private-marker')
    Write-Host "PASS $count journal conflict checks"
} finally {
    [IO.File]::Delete($basePath)
    if ($testPath) { [IO.File]::Delete($testPath) }
}
