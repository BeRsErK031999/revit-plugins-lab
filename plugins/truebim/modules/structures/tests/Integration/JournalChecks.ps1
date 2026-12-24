#Requires -Version 5.1
# Synthetic records only. No Revit installation, model or stored journal is needed.
$ErrorActionPreference = 'Stop'
$checker = Join-Path $PSScriptRoot 'Test-ActiveJournal.ps1'
$events = @(
    'API_SUCCESS Starting External Application: Revit ProjectBrowser, test'
    'API_SUCCESS Starting External Application: LIRA-SAPR, test'
    'API_SUCCESS Starting External Application: TrueBIM.Structures, test'
    '[Jrn.ExternalEventExecution] AddInName: TrueBIM.Structures'
    'standardOpenDocumentFile/ALL_GAPS'
    'Cef command line arguments --disable-renderer-accessibility'
    'API_ERROR Assembly version conflict in some references in Other assembly'
    "Addin's module System.IO.Compression"
    'finished recording journal file'
)
function Assert-JournalResult([string[]]$Lines, [bool]$Expected, [string]$Property) {
    $reader = [IO.StringReader]::new(($Lines -join [Environment]::NewLine))
    try {
        $result = & $checker -Reader $reader -RequireActiveOpen -RequireFinished
        $exitCode = $LASTEXITCODE
        if ($exitCode -ne [int](!$Expected) -or $result.Passed -ne $Expected -or
            !$result.$Property -or $result.OtherApiErrors -ne 1 -or
            !$result.CefAccessibilityWorkaround) { throw "Journal assertion failed for $Property" }
    } finally { $reader.Dispose() }
}
Assert-JournalResult $events $true 'Finished'
foreach ($index in @(0,1,2,3,4,8)) {
    Assert-JournalResult ($events | Where-Object { $_ -ne $events[$index] }) $false 'OtherApiErrors'
}
Assert-JournalResult ($events + 'handWrittenOpenDocumentFile/ALL_GAPS') $false 'BackgroundOpens'
Assert-JournalResult ($events + 'API_ERROR Revit ProjectBrowser') $false 'ProjectBrowserErrors'
Assert-JournalResult ($events + 'API_ERROR LIRA-SAPR') $false 'LiraErrors'
Assert-JournalResult ($events + 'API_ERROR TrueBIM.Structures') $false 'RebarErrors'
Assert-JournalResult ($events + @('API_ERROR Assembly version conflict in TrueBIM.Structures.UI',
    "Addin's module System.IO.Compression")) $false 'RebarCompressionConflicts'
Assert-JournalResult ($events + 'ExceptionCode=0xc0000005') $false 'UnhandledException'
Write-Host 'PASS 13 active document journal checks'
