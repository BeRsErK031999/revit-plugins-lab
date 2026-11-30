param(
    [string] $SourceDirectory = 'C:\Users\Borodin_A\Desktop\Revit\Оформление вертикальных конструкций',
    [string] $ModelFileName = 'D114_Р_КР_КЖ03.2.1_rvt24.rvt',
    [ValidateRange(30, 1800)][int] $TimeoutSeconds = 900,
    [ValidateSet('audit','apply','interactive','acceptance','supplement6','horizontal')][string] $Mode = 'apply',
    [string] $ViewIds = '2310980,2568691',
    [string] $ViewVariants = '',
    [string] $PreviewPayload = '',
    [string] $ModPlusFixtureDirectory = '',
    [string] $ViewNameFilter = '',
    [ValidateSet('Straight','BentSameSide','BentOppositeSides')][string] $Variant = 'Straight',
    [switch] $Viewer
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$harnessRoot = Join-Path $repoRoot 'plugins\truebim\tests\TrueBIM.Revit.VerticalDetailingHarness'
. (Join-Path $PSScriptRoot 'resolve-dotnet-sdk.ps1')
$verticalDotnet = Resolve-DotNetSdk
& $verticalDotnet build (Join-Path $harnessRoot 'TrueBIM.Revit.VerticalDetailingHarness.csproj') -c Release --nologo --verbosity:quiet -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw 'Vertical detailing harness build failed.' }
$runId = [Guid]::NewGuid().ToString('N')
$reportRoot = Join-Path $repoRoot 'tmp\vertical-detailing\native'
$runRoot = Join-Path $reportRoot $runId
New-Item -ItemType Directory -Path $runRoot -Force | Out-Null
$originals = @(Get-ChildItem -LiteralPath $SourceDirectory -File -Filter '*.rvt')
$hashes = @{}
foreach ($file in $originals) {
    $hashes[$file.FullName] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $runRoot $file.Name)
}
$modelCopy = Join-Path $runRoot $ModelFileName
if (-not (Test-Path -LiteralPath $modelCopy -PathType Leaf)) { throw "Model copy not found: $ModelFileName" }
$manifestPath = Join-Path $env:APPDATA "Autodesk\Revit\Addins\2024\TrueBIM.VerticalDetailingHarness.$runId.addin"
$assembly = [Security.SecurityElement]::Escape((Join-Path $harnessRoot 'bin\Release\net48\TrueBIM.Revit.VerticalDetailingHarness.dll'))
$manifest = '<?xml version="1.0" encoding="utf-8"?><RevitAddIns><AddIn Type="Application"><Name>TrueBIM Vertical Detailing Audit</Name><Assembly>' + $assembly + '</Assembly><AddInId>3A2241B6-A5EC-4268-A945-AF9C03999E31</AddInId><FullClassName>TrueBIM.Revit.VerticalDetailingHarness.VerticalDetailingHarnessApplication</FullClassName><VendorId>TRBM</VendorId></AddIn></RevitAddIns>'
if ($ModPlusFixtureDirectory) {
    $manifest = $manifest.Replace('</RevitAddIns>', '<AddIn Type="Application"><Name>TrueBIM ModPlus Compatibility Fixture</Name><Assembly>' + $assembly + '</Assembly><AddInId>4d501f3a-7f5e-4f3b-8733-52586f2548b2</AddInId><FullClassName>TrueBIM.Revit.VerticalDetailingHarness.ModPlusCompatibilityFixtureApplication</FullClassName><VendorId>TRBM</VendorId></AddIn></RevitAddIns>')
}
$previousReport = $env:TRUEBIM_VERTICAL_REPORT
$previousModel = $env:TRUEBIM_VERTICAL_MODEL
$previousMode = $env:TRUEBIM_VERTICAL_MODE
$previousViews = $env:TRUEBIM_VERTICAL_VIEWS
$previousPayload = $env:TRUEBIM_VERTICAL_PAYLOAD
$previousViewNameFilter = $env:TRUEBIM_VERTICAL_VIEW_NAME_FILTER
$previousVariant = $env:TRUEBIM_VERTICAL_VARIANT
$previousViewVariants = $env:TRUEBIM_VERTICAL_VIEW_VARIANTS
$previousModPlus = $env:TRUEBIM_VERTICAL_MODPLUS
$viewerProcess = $null
try {
    [IO.File]::WriteAllText($manifestPath, $manifest)
    $env:TRUEBIM_VERTICAL_REPORT = Join-Path $runRoot 'report.json'
    $env:TRUEBIM_VERTICAL_MODEL = $modelCopy
    $env:TRUEBIM_VERTICAL_MODE = $Mode
    $env:TRUEBIM_VERTICAL_VIEWS = $ViewIds
    $env:TRUEBIM_VERTICAL_PAYLOAD = $PreviewPayload
    $env:TRUEBIM_VERTICAL_VIEW_NAME_FILTER = $ViewNameFilter
    $env:TRUEBIM_VERTICAL_VARIANT = $Variant
    $env:TRUEBIM_VERTICAL_VIEW_VARIANTS = $ViewVariants
    $env:TRUEBIM_VERTICAL_MODPLUS = $ModPlusFixtureDirectory
    $launchArguments = if ($Viewer) { '/viewer' } else { '/nosplash' }
    $viewerProcess = Start-Process -FilePath 'C:\Program Files\Autodesk\Revit 2024\Revit.exe' -ArgumentList $launchArguments -WindowStyle Hidden -PassThru
    [pscustomobject]@{ ProcessId=$viewerProcess.Id; Report=$env:TRUEBIM_VERTICAL_REPORT; Manifest=$manifestPath; RunRoot=$runRoot; SourceHashes=$hashes } | ConvertTo-Json | Set-Content (Join-Path $reportRoot 'active-harness.json')
    Write-Output "Process: $($viewerProcess.Id); report: $env:TRUEBIM_VERTICAL_REPORT"
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline -and -not (Test-Path -LiteralPath $env:TRUEBIM_VERTICAL_REPORT)) {
        if ($viewerProcess.HasExited) { break }
        Start-Sleep -Milliseconds 500
        $viewerProcess.Refresh()
    }
    if (-not (Test-Path -LiteralPath $env:TRUEBIM_VERTICAL_REPORT)) { throw 'Revit did not produce a report; check startup dialogs.' }
    $report = Get-Content -LiteralPath $env:TRUEBIM_VERTICAL_REPORT -Raw | ConvertFrom-Json
    if ($report.FatalError) { throw $report.FatalError }
    if ($Mode -eq 'horizontal') {
        $failed = @($report.Results | Where-Object { -not $_.Stable -or -not $_.CommentsSafe -or -not $_.TagsVisible -or -not $_.Shelves -or -not $_.BreaksAtOffset })
        if ($failed.Count -or -not $report.ManualCommentReplaced) { throw "Horizontal node acceptance failed: $($failed.Name -join ', '). Report: $env:TRUEBIM_VERTICAL_REPORT" }
    }
    if ($Mode -in @('apply','acceptance','supplement6')) {
        $applyReport = if ($Mode -eq 'acceptance') { Get-Content -LiteralPath ($env:TRUEBIM_VERTICAL_REPORT + '.apply.json') -Raw | ConvertFrom-Json } else { $report }
        $failedViews = @($applyReport.Tests | Where-Object { -not $_.First.Succeeded -or -not $_.Second.Succeeded -or -not $_.RepeatStable -or -not $_.ViewUnchanged -or -not $_.ProtectedAnnotationSafe -or -not $_.NativeEqualitySafe -or -not $_.NoManualPitchText -or $_.VisibleAnnotations -ne $_.OwnedAnnotations })
        if (-not $applyReport.ModelUnchanged -or -not $applyReport.QuantityDisabledSafe -or -not $applyReport.CustomNotesSafe -or -not $applyReport.EmptyNotesSafe -or -not $applyReport.TextCommentSafe -or -not $applyReport.SelectionWorks -or -not $applyReport.GeneralPlansRejected -or -not $applyReport.BatchSucceeded -or -not $applyReport.BatchUndoStable -or $failedViews.Count -gt 0) {
            throw "Native acceptance failed. Views: $($failedViews.Name -join ', '). See $env:TRUEBIM_VERTICAL_REPORT"
        }
        if ($PreviewPayload -and -not $applyReport.Preview.Rendered) { throw 'Preview window was not rendered.' }
        if ($PreviewPayload -and -not $applyReport.Preview.SessionSettings.Passed) { throw 'Session settings acceptance failed.' }
        if ($applyReport.SixBars -and -not $applyReport.SixBars.Passed) { throw 'Six irregular bars acceptance failed; see report.' }
        if (-not $applyReport.LowerBreaks.Passed) { throw 'Lower break mirror acceptance failed; see report.' }
        if (@($applyReport.Tests | Where-Object { $_.Supplement4 -and -not $_.Supplement4.Passed }).Count -gt 0) { throw 'Supplement 4 native acceptance failed; see report.' }
        if (@($applyReport.Tests | Where-Object { -not $_.Supplement5.Passed -or -not $_.CropDepthPreserved -or -not $_.RepeatCropStable }).Count -gt 0) { throw 'Crop, callout or upper-reference acceptance failed; see report.' }
        if (@($applyReport.Supplement5Options | Where-Object { -not $_.Passed }).Count -gt 0) { throw 'Supplement 5 disabled options acceptance failed; see report.' }
        if (@($applyReport.Tests | Where-Object { -not $_.Supplement6.Passed }).Count -gt 0) { throw 'Supplement 6 linked reinforcement or elevation fallback acceptance failed; see report.' }
        if ($ModPlusFixtureDirectory -and -not $applyReport.Supplement7.Passed) { throw 'Supplement 7 native acceptance failed; see report.' }
    }
    if ($Mode -eq 'interactive' -and (-not $report.CancelUnchanged -or -not $report.AppliedSucceeded -or -not $report.TemplateToken.Passed -or -not $report.LowerBreaks.Passed)) { throw 'Interactive acceptance failed; see report.' }
    if ($Mode -eq 'acceptance' -and (-not $report.AppliedSucceeded -or -not $report.TemplateToken.Passed -or -not $report.LowerBreaks.Passed)) { throw 'Interactive application failed; see report.' }
    Write-Output "Report: $env:TRUEBIM_VERTICAL_REPORT"
}
finally {
    if ($viewerProcess -and -not $viewerProcess.HasExited) {
        Stop-Process -Id $viewerProcess.Id -Force
        if (-not $viewerProcess.WaitForExit(30000)) { Write-Warning 'Harness Revit is still releasing its assemblies.' }
    }
    if (Test-Path -LiteralPath $manifestPath) { Remove-Item -LiteralPath $manifestPath -Force }
    $env:TRUEBIM_VERTICAL_REPORT = $previousReport
    $env:TRUEBIM_VERTICAL_MODEL = $previousModel
    $env:TRUEBIM_VERTICAL_MODE = $previousMode
    $env:TRUEBIM_VERTICAL_VIEWS = $previousViews
    $env:TRUEBIM_VERTICAL_PAYLOAD = $previousPayload
    $env:TRUEBIM_VERTICAL_VIEW_NAME_FILTER = $previousViewNameFilter
    $env:TRUEBIM_VERTICAL_VARIANT = $previousVariant
    $env:TRUEBIM_VERTICAL_VIEW_VARIANTS = $previousViewVariants
    $env:TRUEBIM_VERTICAL_MODPLUS = $previousModPlus
    foreach ($file in $originals) {
        if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $hashes[$file.FullName]) { throw "Original changed: $($file.FullName)" }
    }
}
