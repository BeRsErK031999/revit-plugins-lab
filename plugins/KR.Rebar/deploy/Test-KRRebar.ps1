#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$PayloadDirectory,
    [ValidateSet('2022','2024')][string]$RevitYear = '2024'
)

# Везде передаётся -TestRoot. В журнал установки Revit и в профиль нет записи.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:verified = 0
$root = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
$testName = 'kr-test-' + [Guid]::NewGuid().ToString('N')
# Windows PowerShell 5.1 can report a missing marker for a valid release beyond MAX_PATH.
# Only shorten the isolated test root. Keep the same marker, GUID and validation rules.
$longest = Join-Path $testName ("Local\KR.Rebar\Revit$RevitYear\Releases\v" + ('0' * 64) + "\KR.Rebar.Revit$RevitYear.dll")
if ((Join-Path $root $longest).Length -ge 248) {
    $root = Join-Path ([IO.Path]::GetTempPath()) 'KR.Rebar\artifacts'
    if ((Join-Path $root $longest).Length -ge 248) { throw 'Set TEMP to a shorter path for installation tests.' }
}
$stage = Join-Path $root $testName
$box = Join-Path $stage 'пакет & проверка'
$payload = Join-Path $box 'payload'
$addinDir = Join-Path $stage "Roaming\Autodesk\Revit\Addins\$RevitYear"
$common = Join-Path $stage "Common\Autodesk\Revit\Addins\$RevitYear"
$localRoot = Join-Path $stage "Local\KR.Rebar\Revit$RevitYear\Releases"
$otherYear = if ($RevitYear -eq '2022') { '2024' } else { '2022' }
$otherDir = Join-Path $stage "Roaming\Autodesk\Revit\Addins\$otherYear"
$otherManifest = Join-Path $otherDir 'KR.Rebar.addin'
$manifest = Join-Path $addinDir 'KR.Rebar.addin'
$installer = Join-Path $box 'Manage-KRRebar.ps1'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
foreach ($folder in @($payload, $addinDir, $common, $otherDir)) {
    [void][IO.Directory]::CreateDirectory($folder)
}
[IO.File]::WriteAllText((Join-Path $stage '.kr-test-root'), 'Test')
[IO.File]::WriteAllText($otherManifest, 'separate host')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Manage-KRRebar.ps1') -Destination $installer
Write-Host "Тестовый каталог: $stage"

function New-KRTestAssembly([string]$Name, [int]$BuildNumber) {
    $cs = Join-Path $stage 'Dummy.cs'
    $dll = Join-Path $payload $Name
    [IO.File]::WriteAllText($cs, '[assembly:System.Reflection.AssemblyVersion("0.1.1.0")] ' +
        "public class Dummy { public int Build { get { return $BuildNumber; } } }")
    & $csc /nologo /target:library /platform:x64 "/out:$dll" $cs
    if ($LASTEXITCODE -ne 0) { throw 'Не удалось создать тестовую сборку.' }
}

function Assert-KRTest([bool]$Condition, [string]$Reason) {
    if (!$Condition) { throw "Сбой теста: $Reason" }
    $script:verified++
    Write-Host "PASS  $Reason"
}

function Assert-KRTestFailure([string]$Action, [string]$Expected, [string]$Year = $RevitYear) {
    $errorText = ''
    try { & $installer -TestRoot $stage -Action $Action -RevitYear $Year | Out-Null }
    catch { $errorText = $_.Exception.Message }
    if ($errorText -notmatch $Expected) { throw "Ожидался отказ '$Expected', получено '$errorText'" }
    $script:verified++
    Write-Host "PASS  $Expected"
}

$main = "KR.Rebar.Revit$RevitYear.dll"
$assemblies = @('KR.Rebar.Core.dll', 'KR.Rebar.Slabs.dll', 'KR.Rebar.UI.dll', $main)
if ($PayloadDirectory) {
    # Имитируем состав 0.1.1 только в изолированном корне. Новый комплект берём из сборки.
    foreach ($filename in $assemblies) { New-KRTestAssembly $filename 1 }
    $legacy = & $installer -TestRoot $stage -Action Install
    $legacyDir = Join-Path $localRoot $legacy.VersionId
    $legacyManifest = [IO.File]::ReadAllText($manifest)
    $pdf = 'KR.Rebar.Pdf.exe'
    $pdfSource = Join-Path $PayloadDirectory $pdf
    $pdfStaged = Join-Path $payload $pdf
    Assert-KRTest ($legacy.Installed -and !$legacy.PreviousId -and
        @(Get-ChildItem -LiteralPath $legacyDir -Force).Count -eq 5 -and
        ![IO.File]::Exists((Join-Path $legacyDir $pdf))) 'Выпуск 0.1.1 из четырёх тестовых DLL установлен без PDF'
    foreach ($filename in $assemblies) {
        Copy-Item -LiteralPath (Join-Path $PayloadDirectory $filename) -Destination (Join-Path $payload $filename)
    }
    Assert-KRTestFailure Install 'Отсутствует модуль PDF'
    Assert-KRTest ([IO.File]::ReadAllText($manifest) -ceq $legacyManifest) 'Неполное обновление сохранило регистрацию 0.1.1'
    Copy-Item -LiteralPath $pdfSource -Destination $pdfStaged
    $real = & $installer -TestRoot $stage -Action Install
    $realDir = Join-Path $localRoot $real.VersionId
    $pdfInstalled = Join-Path $realDir $pdf
    $realManifest = [IO.File]::ReadAllText($manifest)
    Assert-KRTest ($real.Installed -and $real.PreviousId -ceq $legacy.VersionId -and
        $real.VersionId -cne $legacy.VersionId -and @(Get-ChildItem -LiteralPath $realDir -Force).Count -eq 6 -and
        ([xml]$realManifest).RevitAddIns.AddIn.Assembly -eq (Join-Path $realDir $main)) 'Переход с четырёх DLL на реальный пакет из пяти файлов'
    $expectedHash = (Get-FileHash -LiteralPath $pdfSource -Algorithm SHA256).Hash
    Assert-KRTest ((Get-FileHash -LiteralPath $pdfInstalled -Algorithm SHA256).Hash -ceq $expectedHash) 'Хеш установленного модуля PDF совпадает с исходным'
    # Дописываем байты к тестовой копии, сохраняя читаемые метаданные .NET.
    [IO.File]::AppendAllText($pdfInstalled, 'integrity-test')
    try {
        Assert-KRTestFailure Rollback 'целостность'
        Assert-KRTest ([IO.File]::ReadAllText($manifest) -ceq $realManifest -and
            [IO.File]::ReadAllText((Join-Path $addinDir 'KR.Rebar.previous')) -ceq $legacyManifest) 'Подмена PDF блокирует смену регистрации'
    } finally { [IO.File]::Copy($pdfStaged, $pdfInstalled, $true) }
    $legacyBack = & $installer -TestRoot $stage -Action Rollback
    Assert-KRTest ($legacyBack.VersionId -ceq $legacy.VersionId -and $legacyBack.PreviousId -ceq $real.VersionId -and
        [IO.File]::ReadAllText($manifest) -ceq $legacyManifest -and
        ![IO.File]::Exists((Join-Path $legacyDir $pdf))) 'Откат на четыре DLL с исходным манифестом'
    $realBack = & $installer -TestRoot $stage -Action Rollback
    Assert-KRTest ($realBack.VersionId -ceq $real.VersionId -and $realBack.PreviousId -ceq $legacy.VersionId -and
        [IO.File]::ReadAllText($manifest) -ceq $realManifest -and
        (Get-FileHash -LiteralPath $pdfInstalled -Algorithm SHA256).Hash -ceq $expectedHash) 'Возврат нового пакета с проверкой PDF'
    $clean = & $installer -TestRoot $stage -Action Uninstall
    Assert-KRTest (!$clean.Installed -and ![IO.Directory]::Exists($legacyDir) -and ![IO.Directory]::Exists($realDir)) 'Оба тестовых выпуска удалены'
    [IO.File]::Delete($pdfStaged)
}
foreach ($filename in $assemblies) {
    New-KRTestAssembly $filename 1
}
[IO.File]::WriteAllText((Join-Path $payload 'Other.txt'), 'foreign')
Assert-KRTestFailure Install 'Год Revit не совпадает' $otherYear
$mixed = "KR.Rebar.Revit$otherYear.dll"
New-KRTestAssembly $mixed 1
Assert-KRTestFailure Install 'смешаны версии Revit'
[IO.File]::Delete((Join-Path $payload $mixed))
Assert-KRTest (![IO.File]::Exists($manifest)) 'До проверки версии регистрация не создаётся'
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
Assert-KRTest ($one.RevitYear -eq $RevitYear -and $one.Manifest -eq $manifest) "Автовыбор Revit $RevitYear"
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
$newStatus = & $installer -TestRoot $stage -Action Status -RevitYear $RevitYear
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
Assert-KRTest ([IO.File]::ReadAllText($otherManifest) -ceq 'separate host' -and
    ![IO.Directory]::Exists((Join-Path $stage "Local\KR.Rebar\Revit$otherYear"))) "Регистрация Revit $otherYear не изменилась"
Write-Host "Завершено. Проверок регистрации пройдено $script:verified. Revit не запускался."
