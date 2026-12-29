# Framework compiler only. No installation of Revit or Visual Studio is needed.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$files = [string[]]@(
    (Join-Path $root 'src\TrueBIM.Structures.Core\Contracts.cs')
    (Join-Path $root 'src\TrueBIM.Structures.Revit\Writers\ChangeSet.cs')
    (Join-Path $PSScriptRoot 'ChangeTests.cs')
)
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$output = Join-Path $PSScriptRoot '.local'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$exe = Join-Path $output 'ChangeTests.exe'
& $compiler /nologo /target:exe /langversion:5 /platform:x64 /codepage:65001 /warnaserror /optimize+ "/out:$exe" @files
if ($LASTEXITCODE -ne 0) { throw 'Could not compile change-set checks.' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Writer change-set checks failed.' }
