[CmdletBinding()]
param([switch]$Remove)
$ErrorActionPreference = 'Stop'
if (Get-Process -Name Revit -ErrorAction SilentlyContinue) {
    throw 'Закройте Revit перед изменением регистрации проверочных команд.'
}
$folder = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2021'
$manifest = Join-Path $folder 'TrueBIM.Lagarma.Local2021.addin'
if (Test-Path -LiteralPath $manifest) {
    if (-not (Get-Content -LiteralPath $manifest -Raw).Contains('716c9112-883a-4db4-b0ba-b7b51fddb6b1')) {
        throw 'Под этим именем уже зарегистрирована другая надстройка.'
    }
    if ($Remove) {
        Remove-Item -LiteralPath $manifest
        Write-Output 'Регистрация проверки Р11 удалена.'
        return
    }
    throw 'Проверочные команды уже зарегистрированы. Для отключения используйте -Remove.'
}
if ($Remove) { return }
$dll = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'Lagarma.Local2021.dll')).Path
[xml]$template = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Lagarma.addin.template') -Encoding UTF8 -Raw
foreach ($item in $template.RevitAddIns.AddIn) { $item.Assembly = $dll }
[void][System.IO.Directory]::CreateDirectory($folder)
$template.Save($manifest)
Write-Output "Проверочные команды зарегистрированы для текущего пользователя в $manifest"
