#Requires -Version 5.1
[CmdletBinding()]
param([string]$PayloadDirectory)

# Везде передаётся -TestRoot. В журнал установки Revit и в профиль нет записи.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
$stage = Join-Path $root ('kr-test-' + [Guid]::NewGuid().ToString('N'))
$box = Join-Path $stage 'пакет & проверка'
$payload = Join-Path $box 'payload'
$addinDir = Join-Path $stage 'Roaming\Autodesk\Revit\Addins\2024'
$common = Join-Path $stage 'Common\Autodesk\Revit\Addins\2024'
$localRoot = Join-Path $stage 'Local\KR.Rebar\Revit2024\Releases'
$manifest = Join-Path $addinDir 'KR.Rebar.addin'
$installer = Join-Path $box 'Manage-KRRebar.ps1'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
foreach ($folder in @($payload, $addinDir, $common)) {
    [void][IO.Directory]::CreateDirectory($folder)
}
[IO.File]::WriteAllText((Join-Path $stage '.kr-test-root'), 'Test')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Manage-KRRebar.ps1') -Destination $installer
Write-Host "Тестовый каталог: $stage"

function New-KRTestAssembly([string]$Name, [int]$BuildNumber) {
    $cs = Join-Path $stage 'Dummy.cs'
    $dll = Join-Path $payload $Name
    [IO.File]::WriteAllText($cs, "public class Dummy { public int Build { get { return $BuildNumber; } } }")
    & $csc /nologo /target:library /platform:x64 "/out:$dll" $cs
    if ($LASTEXITCODE -ne 0) { throw 'Не удалось создать тестовую сборку.' }
}

function Assert-KRTest([bool]$Condition, [string]$Reason) {
    if (!$Condition) { throw "Сбой теста: $Reason" }
    Write-Host "PASS  $Reason"
}

function Assert-KRTestFailure([string]$Action, [string]$Expected) {
    $errorText = ''
    try { & $installer -TestRoot $stage -Action $Action | Out-Null }
    catch { $errorText = $_.Exception.Message }
    if ($errorText -notmatch $Expected) { throw "Ожидался отказ '$Expected', получено '$errorText'" }
    Write-Host "PASS  $Expected"
}

$main = 'KR.Rebar.Revit2024.dll'
$assemblies = @('KR.Rebar.Core.dll', 'KR.Rebar.Slabs.dll', 'KR.Rebar.UI.dll', $main)
if ($PayloadDirectory) {
    foreach ($filename in $assemblies) {
        Copy-Item -LiteralPath (Join-Path $PayloadDirectory $filename) -Destination (Join-Path $payload $filename)
    }
    $real = & $installer -TestRoot $stage -Action Install
    Assert-KRTest ($real.Installed) 'Пакет зарегистрирован в тестовом каталоге'
    $clean = & $installer -TestRoot $stage -Action Uninstall
    Assert-KRTest (!$clean.Installed) 'Тестовая регистрация пакета удалена'
}
foreach ($filename in $assemblies) {
    New-KRTestAssembly $filename 1
}
[IO.File]::WriteAllText((Join-Path $payload 'Other.txt'), 'foreign')
$other = Join-Path $addinDir 'Other.addin'
[IO.File]::WriteAllText($other, 'keep')
[IO.File]::WriteAllText($manifest, 'other product')
Assert-KRTestFailure Install 'Посторонний'
Assert-KRTest ([IO.File]::ReadAllText($manifest) -eq 'other product') 'Чужой манифест сохранён'
Remove-Item -LiteralPath $manifest
$duplicate = Join-Path $common 'Duplicate.addin'
[IO.File]::WriteAllText($duplicate, '<AddInId>33A29403-6FBC-4A92-A616-BD7C48DB46AB</AddInId>')
Assert-KRTestFailure Install 'другая регистрация'
Remove-Item -LiteralPath $duplicate
$one = & $installer -TestRoot $stage -Action Install
$oneDir = Join-Path $localRoot $one.VersionId
[xml]$xml = [IO.File]::ReadAllText($manifest)
Assert-KRTest ($one.Installed -and $xml.RevitAddIns.AddIn.Type -eq 'Application' -and
    $xml.RevitAddIns.AddIn.FullClassName -eq 'KR.Rebar.Revit2024.App' -and
    $xml.RevitAddIns.AddIn.AddInId -eq '33A29403-6FBC-4A92-A616-BD7C48DB46AB' -and
    $xml.RevitAddIns.AddIn.Assembly -eq (Join-Path $oneDir $main)) 'Пути XML и регистрация приложения'
Assert-KRTest (@(Get-ChildItem -LiteralPath $oneDir -Force).Count -eq 5) 'Только четыре сборки и маркер'
$repeat = & $installer -TestRoot $stage -Action Install
Assert-KRTest ($repeat.VersionId -eq $one.VersionId -and !$repeat.PreviousId) 'Идентичный пакет не создаёт дубликат'
Assert-KRTestFailure Rollback 'Нет предыдущей версии'
Remove-Item -LiteralPath (Join-Path $payload $main)
Assert-KRTestFailure Install 'Отсутствует'
$newStatus = & $installer -TestRoot $stage -Action Status
Assert-KRTest ($newStatus.VersionId -eq $one.VersionId) 'Неудачная подготовка не прерывает работу предыдущей версии'
New-KRTestAssembly $main 2
$handle = [IO.File]::Open($manifest, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $failed = $false
    try { & $installer -TestRoot $stage -Action Install | Out-Null }
    catch { $failed = $true }
} finally { $handle.Dispose() }
$old = & $installer -TestRoot $stage -Action Status
Assert-KRTest ($failed -and $old.VersionId -eq $one.VersionId -and !$old.PreviousId -and
    @(Get-ChildItem -LiteralPath $localRoot -Directory).Count -eq 1) 'Отказ переключения при блокировке сохраняет исходную версию'
$two = & $installer -TestRoot $stage -Action Install
Assert-KRTest ($two.VersionId -ne $one.VersionId -and $two.PreviousId -eq $one.VersionId) 'Обновление'
$keepFile = Join-Path $oneDir 'other.txt'
[IO.File]::WriteAllText($keepFile, 'keep')
New-KRTestAssembly $main 3
$three = & $installer -TestRoot $stage -Action Install
Assert-KRTest ($three.PreviousId -eq $two.VersionId -and $three.VersionId -ne $two.VersionId -and
    [IO.File]::ReadAllText($keepFile) -eq 'keep') 'Обновление и сохранение стороннего файла'
$back = & $installer -TestRoot $stage -Action Rollback
Assert-KRTest ($back.VersionId -eq $two.VersionId -and $back.PreviousId -eq $three.VersionId) 'Возврат предыдущей версии'
$current = Join-Path (Join-Path $localRoot $back.VersionId) '.kr-rebar-release'
$original = [IO.File]::ReadAllText($current)
[IO.File]::WriteAllText($current, 'mismatch')
Assert-KRTestFailure Uninstall 'целостность'
[IO.File]::WriteAllText($current, $original)
$gone = & $installer -TestRoot $stage -Action Uninstall
Assert-KRTest (!$gone.Installed -and !$gone.PreviousId -and [IO.File]::ReadAllText($other) -eq 'keep' -and
    !(Test-Path -LiteralPath (Join-Path $localRoot $two.VersionId)) -and
    !(Test-Path -LiteralPath (Join-Path $localRoot $three.VersionId))) 'Удаление только собственных файлов'
$repeat = & $installer -TestRoot $stage -Action Uninstall
Assert-KRTest (!$repeat.Installed) 'Повторное удаление'
Write-Host 'Завершено. Проверены сценарии регистрации на тестовых DLL, Revit не запускался.'
