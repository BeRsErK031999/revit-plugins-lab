#Requires -Version 5.1
# Synthetic sessions only. Check both direct exit and the deferred Revit command.
$ErrorActionPreference = 'Stop'
$test = Join-Path $PSScriptRoot 'Measure-RevitExit.ps1'
$start = "'C 31-Dec-2024 23:59:49.000;  started recording journal file"
$queue = @(
    "'H 31-Dec-2024 23:59:50.000;   0:<"
    'Jrn.Directive _'
    '"IdleTimeTaskSymbol" , "2.PostCommandTask"'
    "'H 01-Jan-2025 00:00:00.010;   0:<"
    'Jrn.Directive _'
    '"IdleTimeTaskInvocation" , "2.PostCommandTask" , 0 _'
    ', "{}"'
)
$exitLines = @(
    "'E 01-Jan-2025 00:00:00.020;   0:<"
    'Jrn.Command "Internal" , "Synthetic private-marker , ID_APP_EXIT"'
    "'E 01-Jan-2025 00:00:00.520;   0:<"
    "' [Jrn.CloseRevitMainFrame]"
)
$end = @(
    "'C 01-Jan-2025 00:00:02.500;  <-desktop ExitNativeInstance"
    "'C 01-Jan-2025 00:00:02.520;  finished recording journal file"
)
$file = [IO.Path]::GetTempFileName()
$count = 0
function Assert-Timing([string[]]$Lines, $QueueMs=$null, [switch]$Reject) {
    $script:count++
    [IO.File]::WriteAllLines($file, $Lines)
    $out = & $test $file -WarningAction SilentlyContinue
    if ($Reject) {
        if ($LASTEXITCODE -ne 2 -or $out) { throw "Accepted unsafe case $count" }
    } elseif ($LASTEXITCODE -ne 0 -or $out.PostedToCommandMs -ne $QueueMs -or
        $out.CommandToFrameMs -ne 500 -or $out.FrameToFinishMs -ne 2000 -or
        $out.CommandToFinishMs -ne 2500 -or ($out | ConvertTo-Json) -match 'private-marker') {
        throw "Timing case $count failed"
    }
}
try {
    $plain = @($start) + $exitLines + $end
    $post = @($start) + $queue + $exitLines + $end
    Assert-Timing $plain
    Assert-Timing $post 10020
    Assert-Timing (@($start) + $queue + $exitLines + $queue[3..5] + ', "end"' + $end) 10020
    Assert-Timing (@($start) + $queue + 'Jrn.Command "Internal" , "Other , ID_OTHER"' + $exitLines + $end)
    Assert-Timing (@($start) + $queue[0..2] + $exitLines + $end)
    Assert-Timing ($post -replace '00:00:00.520','00:00:00.001') -Reject
    Assert-Timing ($plain -replace '00:00:00.020','bad-time') -Reject
    Assert-Timing ($plain + $plain) -Reject
    Assert-Timing ($plain[0..5]) -Reject
    Assert-Timing (@($start) + $exitLines + $exitLines + $end) -Reject
    Assert-Timing (@($start) + $exitLines + 'ExceptionCode=0xc0000005' + $end) -Reject
    Write-Host "PASS $count Revit exit checks"
} finally { [IO.File]::Delete($file) }
