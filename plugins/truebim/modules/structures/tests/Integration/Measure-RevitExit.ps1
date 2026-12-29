#Requires -Version 5.1
# One completed journal. No raw lines, paths or model identifiers in the output.
[CmdletBinding()]
param([Parameter(Mandatory, Position=0)][string]$Path)
$ErrorActionPreference = 'Stop'
$reader = $start = $posted = $invoked = $command = $frame = $nativeExit = $finish = $null
$taskId = $null
$stamp = "^\s*'[CEH] (\d{1,2}-[A-Za-z]{3}-\d{4} \d{2}:\d{2}:\d{2}\.\d{3});"
function Get-JournalTime([string]$Text) {
    if ($Text -notmatch $stamp) { throw 'Missing time' }
    [datetime]::ParseExact($Matches[1], 'd-MMM-yyyy HH:mm:ss.fff', [cultureinfo]::InvariantCulture)
}
try {
    $reader = [IO.File]::OpenText((Get-Item -LiteralPath $Path).FullName)
    $prev = $older = ''
    while ($null -ne ($line = $reader.ReadLine())) {
        if ($finish -and $line.Trim()) { throw 'Trailing data' }
        if ($line -match 'unhandledExceptionFilter is executed|\bExceptionCode=0x') { throw 'Crash' }
        if ($line -match ';\s+started recording journal file\s*$') {
            if ($start) { throw 'Multiple sessions' }
            $start = Get-JournalTime $line
        } elseif (!$command -and $line -match '"IdleTimeTaskSymbol"\s*,\s*"(\d+\.PostCommandTask)"') {
            $taskId = $Matches[1]
            $posted = Get-JournalTime $older
            $invoked = $null
        } elseif (!$command -and $line -match '"IdleTimeTaskInvocation"\s*,\s*"(\d+\.PostCommandTask)"') {
            if ($taskId -eq $Matches[1] -and !$invoked) {
                $invoked = Get-JournalTime $older
            } else { $posted = $invoked = $taskId = $null }
        } elseif ($line -match '^\s*Jrn\.Command\b') {
            if ($line -match ',\s*ID_APP_EXIT"\s*$') {
                if ($command -or !$start) { throw 'Ambiguous exit' }
                $command = Get-JournalTime $prev
                if (!$invoked) { $posted = $null }
            } elseif (!$command) { $posted = $invoked = $taskId = $null }
        } elseif ($line -match '\[Jrn\.CloseRevitMainFrame\]') {
            if (!$command -or $frame) { throw 'Ambiguous frame' }
            $frame = Get-JournalTime $prev
        } elseif ($line -match ';\s+<-desktop ExitNativeInstance\s*$') {
            if (!$frame -or $nativeExit) { throw 'Unexpected exit' }
            $nativeExit = Get-JournalTime $line
        } elseif ($line -match ';\s+finished recording journal file\s*$') {
            if (!$nativeExit) { throw 'Missing exit' }
            $finish = Get-JournalTime $line
        }
        $older = $prev
        $prev = $line
    }
    if (!$finish -or $start -gt $command -or $command -gt $frame -or
        $frame -gt $nativeExit -or $nativeExit -gt $finish -or
        ($posted -and ($posted -lt $start -or $posted -gt $invoked -or $invoked -gt $command))) {
        throw 'Invalid timing'
    }
    $queueMs = if ($posted) { ($command - $posted).TotalMilliseconds }
    [pscustomobject]@{
        PostedToCommandMs = $queueMs
        CommandToFrameMs = ($frame - $command).TotalMilliseconds
        FrameToFinishMs = ($finish - $frame).TotalMilliseconds
        CommandToFinishMs = ($finish - $command).TotalMilliseconds
    }
} catch {
    Write-Warning 'Cannot measure one complete, unambiguous Revit exit.'
    exit 2
} finally {
    if ($reader) { $reader.Dispose() }
}
exit 0
