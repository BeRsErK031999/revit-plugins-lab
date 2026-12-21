[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $CatalogDirectory,
    [string] $InnoCompilerPath = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    [string] $OutputDirectory = "$PSScriptRoot\..\..\..\dist\lagarma"
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
$catalog = (Resolve-Path -LiteralPath $CatalogDirectory).Path
$out = [IO.Path]::GetFullPath($OutputDirectory)
$project = Join-Path $root 'src\Lagarma.Revit2021.csproj'
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version
. "$root\..\truebim\scripts\resolve-dotnet-sdk.ps1"
$dotnet = Resolve-DotNetSdk
# Build into a fresh staging directory. Never package user RVT backups, other DLLs or logs.
$stage = Join-Path $out ('payload-' + [guid]::NewGuid().ToString('N'))
$content = Join-Path $stage 'Материалы'
$null = New-Item -ItemType Directory -Path $content -Force
$items = @(
    'ЛАГАРМА — Каталог и системные трубы.rvt', 'ЛАГАРМА — После нарезки.rvt',
    'ЛАГАРМА — Раструб Р11.rfa', 'ЛАГАРМА Р11 — Труба раструбная.rfa', 'ЛАГАРМА Р20 — Отвод.rfa',
    'До.png', 'После.png'
)
foreach ($item in $items) {
    $from = Join-Path $catalog $item
    if ((Get-Item -LiteralPath $from).Length -lt 1000) { throw "Неполный файл $item" }
    Copy-Item -LiteralPath $from -Destination $content
}
Copy-Item -LiteralPath "$root\docs\Как начать.html" -Destination $content
& $dotnet build $project -c Release -o $stage
if ($LASTEXITCODE) { throw 'Lagarma build failed.' }
$dll = Join-Path $stage 'Lagarma.Revit2021.dll'
if ([Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString(3) -ne $version) { throw 'Wrong DLL version.' }
& $InnoCompilerPath "/DRelease=$version" "/DPayload=$stage" "/O$out" "$root\installer\Lagarma.iss"
if ($LASTEXITCODE) { throw 'Inno Setup failed.' }
$exe = Join-Path $out "Lagarma-Revit-2021-Setup-$version.exe"
if ((Get-Item $exe).VersionInfo.ProductVersion.Trim() -ne $version) { throw 'Wrong EXE version.' }
Get-FileHash -LiteralPath $exe -Algorithm SHA256
