[CmdletBinding()]
param([switch]$Remove, [switch]$IncludeChecks)
$ErrorActionPreference = 'Stop'
if (Get-Process -Name Revit -ErrorAction SilentlyContinue) {
    throw 'Закройте Revit перед изменением подключения ЛАГАРМА.'
}
$folder = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2021'
$manifest = Join-Path $folder 'TrueBIM.Lagarma.Local2021.addin'
if (Test-Path -LiteralPath $manifest) {
    if (-not (Get-Content -LiteralPath $manifest -Raw).Contains('8e363e64-0a91-476e-a169-ab98d05e9051')) {
        throw 'Под этим именем уже зарегистрирована другая надстройка.'
    }
    if ($Remove) {
        Remove-Item -LiteralPath $manifest
        Write-Output 'ЛАГАРМА отключена.'
        return
    }
    throw 'ЛАГАРМА уже подключена. Для отключения используйте -Remove.'
}
if ($Remove) { return }
$dll = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'Lagarma.Local2021.dll')).Path
[xml]$template = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Lagarma.addin.template') -Encoding UTF8 -Raw
if (-not $IncludeChecks) {
    $check = $template.SelectSingleNode("/RevitAddIns/AddIn[@Type='Command']")
    if ($check) { [void]$check.ParentNode.RemoveChild($check) }
}
foreach ($item in $template.RevitAddIns.AddIn) { $item.Assembly = $dll }
[void][System.IO.Directory]::CreateDirectory($folder)
$template.Save($manifest)
Write-Output "ЛАГАРМА подключена к Revit 2021 для текущего пользователя в $manifest"
