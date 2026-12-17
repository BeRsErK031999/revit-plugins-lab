param(
    [Parameter(Mandatory)] [string] $InstallerPath,
    [Parameter(Mandatory)] [string] $PreviousInstallerPath
)
$ErrorActionPreference = 'Stop'
$current = Get-Item -LiteralPath $InstallerPath
$previous = Get-Item -LiteralPath $PreviousInstallerPath
$version = $current.VersionInfo.ProductVersion.Trim()
$oldVersion = $previous.VersionInfo.ProductVersion.Trim()
if ([version]$oldVersion -ge [version]$version) { throw 'Supply two TrueBIM installers in descending version order.' }

# Exercise the real script against an isolated checkout and an empty local release folder.
$temp = [IO.Path]::GetTempPath()
$testRoot = Join-Path $temp ('truebim-publish-' + [guid]::NewGuid().ToString('N'))
$product = Join-Path $testRoot 'plugins\truebim'
$scripts = Join-Path $product 'scripts'
$publisher = Join-Path $scripts 'publish-release.ps1'
$notes = Join-Path $product 'release-notes.json'
$release = Join-Path $testRoot 'release'
$manifest = Join-Path $release 'TrueBIM-release.json'
$arguments = @{ InstallerPath=$current.FullName; PreviousInstallerPath=$previous.FullName; ReleaseDirectory=$release }

function Assert-RejectedNotes([string] $Expected) {
    try { & $publisher @arguments | Out-Null }
    catch {
        if ($_.Exception.Message -notlike "*$Expected*") { throw }
        if (Get-ChildItem -LiteralPath $release -Force) { throw 'Invalid notes resulted in release files.' }
        return
    }
    throw "Expected publication to fail: $Expected"
}

New-Item -ItemType Directory -Path $testRoot | Out-Null
try {
    New-Item -ItemType Directory -Path $scripts, $release | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'publish-release.ps1') -Destination $publisher
    [IO.File]::WriteAllText((Join-Path $product 'Version.props'), "<Project><PropertyGroup><Version>$version</Version></PropertyGroup></Project>")

    Assert-RejectedNotes 'File not found'
    [IO.File]::WriteAllText($notes, ('{"' + $oldVersion + '":["Old"]}'))
    Assert-RejectedNotes "Add a list of changes for TrueBIM $version"
    foreach ($value in @('[]', 'null', '"Text"', '["  "]', '["First",42]')) {
        [IO.File]::WriteAllText($notes, ('{"' + $version + '":' + $value + '}'))
        Assert-RejectedNotes "for $version"
    }
    [IO.File]::WriteAllText($notes, ('[{"' + $version + '":["Text"]}]'))
    Assert-RejectedNotes 'JSON object'

    $changes = [ordered]@{ $oldVersion=@('History'); $version=@(' First ', 'Second') }
    [IO.File]::WriteAllText($notes, ($changes | ConvertTo-Json))
    & $publisher @arguments | Out-Null
    $published = [IO.File]::ReadAllText($manifest) | ConvertFrom-Json
    if ($published.latest.version -ne $version -or $published.previous.version -ne $oldVersion -or
        ($published.releaseNotes.$version -join '|') -cne 'First|Second') { throw 'Default notes or installer versions differ.' }

    $override = Join-Path $testRoot 'override.json'
    [IO.File]::WriteAllText($override, (@{ $version=@('Revised'); $oldVersion=@('Corrected') } | ConvertTo-Json))
    & $publisher @arguments -ReleaseNotesPath $override | Out-Null
    $revised = [IO.File]::ReadAllText($manifest) | ConvertFrom-Json
    if ($revised.releaseNotes.$version[0] -cne 'Revised') { throw 'Explicit notes were ignored.' }
    & $publisher @arguments | Out-Null
    $repeat = [IO.File]::ReadAllText($manifest) | ConvertFrom-Json
    if ($repeat.releaseNotes.$oldVersion[0] -cne 'Corrected' -or $repeat.previous.sha256 -ne $published.previous.sha256) {
        throw 'Default publication lost a historical correction or changed the rollback installer.'
    }

    $before = (Get-FileHash -LiteralPath $manifest).Hash
    [IO.File]::WriteAllText($override, '{}')
    try { & $publisher @arguments -ReleaseNotesPath $override | Out-Null; throw 'Missing notes accepted.' }
    catch { if ($_.Exception.Message -notlike "*Add a list of changes for TrueBIM $version*") { throw } }
    if ((Get-FileHash -LiteralPath $manifest).Hash -ne $before) { throw 'A rejected update changed the manifest.' }
    "PASS: $oldVersion -> $version, mandatory notes, explicit path, history and repeat publication."
} finally {
    $resolved = (Resolve-Path -LiteralPath $testRoot).Path
    if ([IO.Path]::GetFullPath($testRoot) -eq $resolved -and (Split-Path $resolved -Leaf) -match '^truebim-publish-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
