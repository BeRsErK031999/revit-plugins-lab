# Isolated fixtures, Framework compiler only. Does not launch Revit or open the user's log.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$files = [string[]]@(
    (Join-Path $root 'src\TrueBIM.Structures.Revit\Team\TeamData.cs')
    (Join-Path $root 'src\TrueBIM.Structures.Revit\Team\TeamLog.cs')
    (Join-Path $root 'tests\Slabs.Tests\TeamTests.cs')
    (Join-Path $PSScriptRoot 'TeamChecks.cs')
)
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$output = Join-Path $PSScriptRoot '.local'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$exe = Join-Path $output 'TeamChecks.exe'
& $compiler /nologo /target:exe /langversion:5 /platform:x64 /codepage:65001 /warnaserror /optimize+ "/out:$exe" @files
if ($LASTEXITCODE -ne 0) { throw 'Could not compile team checks.' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Team checks failed.' }
