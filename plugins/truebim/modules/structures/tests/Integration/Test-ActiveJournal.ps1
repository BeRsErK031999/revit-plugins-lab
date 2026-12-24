#Requires -Version 5.1
# Read one Revit journal. Never echo file names, journal lines or document data.
# Exit 0 = passed, 1 = failed checks, 2 = cannot read. Finished is reported
# independently so an open session can also be inspected before closing Revit.
[CmdletBinding(DefaultParameterSetName='File')]
param(
    [Parameter(Mandatory, Position=0, ParameterSetName='File')]
    [Alias('Journal')][string]$Path,
    [Parameter(Mandatory, ParameterSetName='Memory')]
    [System.IO.TextReader]$Reader,
    [switch]$RequireActiveOpen,
    [switch]$RequireFinished
)

$ErrorActionPreference = 'Stop'
$counts = [ordered]@{
    ProjectBrowserStarted = $false
    LiraStarted = $false
    RebarStarted = $false
    RebarActivity = 0
    ActiveOpens = 0
    BackgroundOpens = 0
    ProjectBrowserErrors = 0
    LiraErrors = 0
    RebarErrors = 0
    RebarCompressionConflicts = 0
    OtherApiErrors = 0
    UnhandledException = $false
    CefAccessibilityWorkaround = $false
    Finished = $false
}
$fileMode = $PSCmdlet.ParameterSetName -eq 'File'
$stream = $null
$rebarConflict = $false
try {
    if ($fileMode) {
        # Revit may still hold the journal open. All diagnostic markers are ASCII.
        $name = (Get-Item -LiteralPath $Path -Force).FullName
        $stream = [IO.File]::Open($name, 'Open', 'Read', [IO.FileShare]::ReadWrite)
        $Reader = [IO.StreamReader]::new($stream)
    }
    while ($null -ne ($line = $Reader.ReadLine())) {
        # Revit lists conflicting dependencies on the following lines; count the
        # owning assembly once, even when it reports several dependencies.
        if ($rebarConflict -and $line -match "Addin's module ") {
            if ($line -match "Addin's module System\.IO\.Compression\b") {
                $counts.RebarCompressionConflicts++
            }
            continue
        }
        $rebarConflict = $false
        if ($line -match 'unhandledExceptionFilter is executed|\bExceptionCode=0xc0000005\b') {
            $counts.UnhandledException = $true
        }
        elseif ($line -match 'Cef command line arguments.*--disable-renderer-accessibility\b') {
            $counts.CefAccessibilityWorkaround = $true
        }
        elseif ($line -match '\bAPI_ERROR\b') {
            if ($line -match '\b(?:TrueBIM(?:\.Structures)?|KR\.Rebar)\b') {
                $counts.RebarErrors++
                $rebarConflict = $line -match 'Assembly version conflict'
            }
            elseif ($line -match '\bProjectBrowser\b') { $counts.ProjectBrowserErrors++ }
            elseif ($line -match '\bLIRA[- ]SAPR\b') { $counts.LiraErrors++ }
            else { $counts.OtherApiErrors++ }
        }
        elseif ($line -match '\bAPI_SUCCESS\b.*Starting External Application:\s*([^,]+)') {
            switch -Regex ($Matches[1]) {
                '^Revit ProjectBrowser\b' { $counts.ProjectBrowserStarted = $true }
                '^LIRA[- ]SAPR\b'         { $counts.LiraStarted = $true }
                '^(?:TrueBIM(?:\.Structures)?|KR\.Rebar)\b'            { $counts.RebarStarted = $true }
            }
        }
        elseif ($line -match '\[Jrn\.ExternalEventExecution\].*AddInName:\s*(?:TrueBIM(?:\.Structures)?|KR\.Rebar)\b|"Transaction Successful"\s*,\s*"(?:TrueBIM(?:\.Structures)?|KR\.Rebar)\b|Execute external command:.*\b(?:TrueBIM(?:\.Structures)?|KR\.Rebar)\b') {
            $counts.RebarActivity++
        }
        elseif ($line -match 'standardOpenDocumentFile/ALL_GAPS') { $counts.ActiveOpens++ }
        elseif ($line -match 'handWrittenOpenDocumentFile/ALL_GAPS') { $counts.BackgroundOpens++ }
        elseif ($line -match 'finished recording journal file') { $counts.Finished = $true }
    }
}
catch {
    [Console]::Error.WriteLine('Unable to read the Revit journal.')
    exit 2
}
finally {
    if ($fileMode -and $Reader) { $Reader.Dispose() }
    if ($stream) { $stream.Dispose() }
}

$counts.Passed = $counts.ProjectBrowserStarted -and $counts.LiraStarted -and
    $counts.RebarStarted -and $counts.RebarActivity -gt 0 -and
    !$counts.UnhandledException -and (!$RequireFinished -or $counts.Finished) -and
    ($counts.ProjectBrowserErrors + $counts.LiraErrors + $counts.RebarErrors) -eq 0 -and
    (!$RequireActiveOpen -or ($counts.ActiveOpens -gt 0 -and $counts.BackgroundOpens -eq 0))
[pscustomobject]$counts
if (!$counts.Passed) { exit 1 }
exit 0
