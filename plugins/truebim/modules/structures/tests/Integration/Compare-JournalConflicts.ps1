#Requires -Version 5.1
# Compare two completed Revit 2024 journals, first without and then with TrueBIM.Structures.
# 0 = identical or fewer conflicts, 1 = regression, 2 = invalid comparison.
# Never print paths or raw journal text.
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)][string]$Baseline,
    [Parameter(Mandatory, Position=1)][string]$Current
)
$ErrorActionPreference = 'Stop'

function Read-ConflictJournal([string]$Path, [bool]$ExpectRebar) {
    $build = $release = $owner = ''
    $started = $finished = $exited = $rebar = $browser = $false
    $other = 0
    $owners = [Collections.Generic.List[string]]::new()
    $pairs = [Collections.Generic.List[string]]::new()
    $version = '(\d+(?:\.\d+){3})'
    $dependency = "^\s*'Addin's module ([\w.+-]+) of version $version conflicts with same preloaded module of version $version(\s+\})?\s*$"
    $name = (Get-Item -LiteralPath $Path).FullName
    $reader = [IO.File]::OpenText($name)
    try {
        while ($null -ne ($line = $reader.ReadLine())) {
            if ($finished -and $line.Trim()) { throw 'Trailing data' }
            if (!$ExpectRebar -and $line -match '\bAPI_(?:SUCCESS|ERROR)\b.*\b(?:TrueBIM(?:\.Structures)?|KR\.Rebar)\b') {
                throw 'Plugin present in baseline'
            }
            if ($owner) {
                if ($line -notmatch $dependency) { throw 'Invalid conflict block' }
                $pairs.Add("$owner $($Matches[1]) $($Matches[2]) $($Matches[3])")
                if ($Matches[4]) { $owner = '' }
            }
            elseif ($line -match "^'C .+;\s+started recording journal file\s*$") {
                if ($started) { throw 'Multiple sessions' }
                $started = $true
            }
            elseif ($line -match "^' Build: (\d{8}_\d{4}\(x64\))\s*$") {
                if (!$started -or $build) { throw 'Invalid build' }
                $build = $Matches[1]
            }
            elseif ($line -match "^' Release: (2024(?:\.\d+)*)\s*$") {
                if (!$build -or $release) { throw 'Invalid release' }
                $release = $Matches[1]
            }
            elseif ($line -match '\bAPI_ERROR\b') {
                if (!$release -or $exited) { throw 'Unexpected record position' }
                if ($line -match "^\s*'\s+\d+:< API_ERROR \{ : Assembly version conflict in some references in ([\w.+-]+) assembly\s*$") {
                    $owner = $Matches[1]
                    $owners.Add($owner)
                } else { $other++ }
            }
            elseif ($line -match "Addin's module |unhandledExceptionFilter is executed|\bExceptionCode=0x") {
                throw 'Invalid session or orphaned conflict'
            }
            elseif ($line -match '\bAPI_SUCCESS\b.*Starting External Application:\s*(?:TrueBIM(?:\.Structures)?|KR\.Rebar)\b') {
                if (!$release -or $rebar -or $exited) { throw 'Unexpected registration' }
                $rebar = $true
            }
            elseif ($line -match '\bAPI_SUCCESS\b.*Starting External Application:\s*Revit ProjectBrowser\b') {
                if (!$release -or $exited) { throw 'Unexpected registration' }
                $browser = $true
            }
            elseif ($line -match "^'C .+;\s+<-desktop ExitNativeInstance\s*$") {
                if (!$release -or $exited) { throw 'Invalid shutdown' }
                $exited = $true
            }
            elseif ($line -match "^'C .+;\s+finished recording journal file\s*$") {
                if (!$exited) { throw 'Missing shutdown' }
                $finished = $true
            }
        }
    } finally { $reader.Dispose() }
    if (!$finished -or !$browser -or $owner -or $rebar -ne $ExpectRebar) { throw 'Incomplete or wrong session' }
    [pscustomobject]@{
        Build=$build; Release=$release; Owners=$owners; Pairs=$pairs; Other=$other
    }
}

# Keep multiplicities, even when several blocks mention the same dependency.
function Get-Excess($Left, $Right) {
    $counts = [Collections.Hashtable]::new([StringComparer]::Ordinal)
    foreach ($key in $Right) { $counts[$key]++ }
    foreach ($key in $Left) {
        if ($counts[$key]) { $counts[$key]-- } else { $key }
    }
}

try {
    $stage = 'Invalid baseline journal'
    $before = Read-ConflictJournal $Baseline $false
    $stage = 'Invalid current journal'
    $after = Read-ConflictJournal $Current $true
    $stage = 'Different Revit builds'
    if ($before.Build -cne $after.Build -or $before.Release -cne $after.Release) {
        throw 'Different hosts'
    }
    $stage = 'Cannot compare journals'
    $newBlocks = @(Get-Excess $after.Owners $before.Owners)
    $added = @(Get-Excess $after.Pairs $before.Pairs)
    $removed = @(Get-Excess $before.Pairs $after.Pairs)
    $other = $before.Other + $after.Other
    $passed = !$newBlocks.Count -and !$added.Count -and !$other
    [pscustomobject]@{
        Release=$after.Release; Build=$after.Build
        BaselineBlocks=$before.Owners.Count; CurrentBlocks=$after.Owners.Count
        BaselinePairs=$before.Pairs.Count; CurrentPairs=$after.Pairs.Count
        NewBlocks=$newBlocks; Added=$added; Removed=$removed; OtherApiErrors=$other
        Passed=$passed
    }
} catch {
    [pscustomobject]@{Passed=$false; Problem=$stage}
    exit 2
}
if (!$passed) { exit 1 }
exit 0
