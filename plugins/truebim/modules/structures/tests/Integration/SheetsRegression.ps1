# Revit is not required. Run in Windows PowerShell or pwsh.
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$output=Join-Path $PSScriptRoot '.local'
[void][IO.Directory]::CreateDirectory($output)
$exe=Join-Path $output 'SheetsRegression.exe'
$files=[string[]]@(
    (Join-Path $root 'src\TrueBIM.Structures.Revit\Sheets\SheetRules.cs')
    (Join-Path $root 'tests\Slabs.Tests\SheetsTests.cs')
    (Join-Path $PSScriptRoot 'SheetsRegression.cs')
)
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /langversion:5 /platform:x64 /warnaserror /codepage:65001 "/out:$exe" @files
if($LASTEXITCODE -ne 0){throw 'Compilation of sheet regression tests failed.'}
& $exe
if($LASTEXITCODE -ne 0){throw 'Sheet regression tests failed.'}
