#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()][string]$SetupPath,
    [ValidateNotNullOrEmpty()][string]$PreviousPackage
)

# Все действия EXE и Manage-KRRebar.ps1 относятся только к одному новому профилю.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$setup = Get-Item -LiteralPath $SetupPath -Force
if ($setup.PSIsContainer -or $setup.Extension -ne '.exe') { throw 'Укажите файл установщика .exe.' }
$project = Split-Path -Parent $PSScriptRoot
$manager = Join-Path $PSScriptRoot 'Manage-KRRebar.ps1'
$artifacts = Join-Path $project 'artifacts'
$props = [xml][IO.File]::ReadAllText((Join-Path $project 'Directory.Build.props'))
$expected = [version]($props.Project.PropertyGroup.Version + '.0')
$year = '2024'
$adapter = "KR.Rebar.Revit$year.dll"
$modules = @('KR.Rebar.Core.dll', 'KR.Rebar.Slabs.dll', 'KR.Rebar.UI.dll', $adapter, 'KR.Rebar.Pdf.exe')
if (!$PreviousPackage) {
    $candidate = Join-Path $artifacts 'KR.Rebar-0.4.1-Revit2024.zip'
    if ([IO.File]::Exists($candidate)) { $PreviousPackage = $candidate }
}
if ($PreviousPackage) { $PreviousPackage = (Get-Item -LiteralPath $PreviousPackage).FullName }

$root = Join-Path $artifacts ('kr-test-' + [Guid]::NewGuid().ToString('N'))
$marker = Join-Path $root '.kr-test-root'
$addins = Join-Path $root "Roaming\Autodesk\Revit\Addins\$year"
$common = Join-Path $root "Common\Autodesk\Revit\Addins\$year"
$releases = Join-Path $root "Local\KR.Rebar\Revit$year\Releases"
$manifest = Join-Path $addins 'KR.Rebar.addin'
$backup = Join-Path $addins 'KR.Rebar.previous'
if ((Join-Path $releases ("v" + ('0' * 64) + "\$adapter")).Length -ge 248) {
    throw 'Для проверки в Windows PowerShell 5.1 переместите проект в более короткий путь.'
}
if ((Test-Path -LiteralPath $artifacts) -and
    ((Get-Item -LiteralPath $artifacts -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Для проверки нужен обычный каталог artifacts.'
}
[void](New-Item -ItemType Directory -Path $root)
[IO.File]::WriteAllText($marker, 'Test')
$script:run = 0
Write-Host "Изолированный каталог проверки $root"

function Assert-KRSetupCheck([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw "Сбой проверки установки. $Message" }
    Write-Host "PASS  $Message"
}

function Get-KRProfileSnapshot {
    $entries = foreach ($name in 'Roaming', 'Common', 'Local') {
        $folder = Join-Path $root $name
        if (![IO.Directory]::Exists($folder)) { continue }
        $folder
        foreach ($item in Get-ChildItem -LiteralPath $folder -Recurse -Force) {
            $item.FullName
            if (!$item.PSIsContainer) {
                "$($item.FullName) $($item.LastWriteTimeUtc.Ticks) $((Get-FileHash -LiteralPath $item.FullName).Hash)"
            }
        }
    }
    return (($entries | Sort-Object) -join "`n")
}

function Invoke-KRSetupCheck {
    param(
        [Parameter(Mandatory = $true)]
        [ValidateSet('Status','Install','Rollback','Uninstall')][string]$Action,
        [switch]$ExpectFailure
    )
    if (![IO.File]::Exists($marker)) { throw 'Отсутствует маркер тестового профиля.' }
    $script:run++
    $report = Join-Path $root ("{0:00}-{1}.txt" -f $script:run, $Action)
    if (Test-Path -LiteralPath $report) { throw "Повторный путь для отчёта $report" }
    $checkState = $ExpectFailure -or $Action -eq 'Status'
    if ($checkState) { $before = Get-KRProfileSnapshot }
    $arguments = '--test-root "{0}" --action {1} --report "{2}"' -f $root, $Action, $report
    $process = Start-Process -FilePath $setup.FullName -ArgumentList $arguments -WorkingDirectory $root `
        -WindowStyle Hidden -PassThru -Wait
    if (![IO.File]::Exists($report)) { throw "Не получен отчёт $report. Код $($process.ExitCode)." }
    $message = [IO.File]::ReadAllText($report, [Text.UTF8Encoding]::new($false, $true))
    if ([string]::IsNullOrWhiteSpace($message) -or $process.ExitCode -lt 0 -or
        ($ExpectFailure.IsPresent -ne ($process.ExitCode -ne 0))) {
        throw "Действие $Action, код $($process.ExitCode). Отчёт $report. $message"
    }
    if ($checkState) {
        Assert-KRSetupCheck ($before -ceq (Get-KRProfileSnapshot)) "Шаг $script:run, $Action сохраняет профиль без изменений"
    }
}

function Get-KRSetupRegistration {
    # Штатный скрипт независимо сверяет XML, идентификаторы, хеши и маркеры обеих версий.
    return (& $manager -TestRoot $root -Action Status -RevitYear $year)
}

function Install-KRPreviousPackage {
    # Из архива читаются только известные сборки. Скрипты из ZIP не запускаются.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $stage = Join-Path $root 'old'
    $payload = Join-Path $stage 'payload'
    [void][IO.Directory]::CreateDirectory($payload)
    $zip = [IO.Compression.ZipFile]::OpenRead($PreviousPackage)
    try {
        foreach ($name in $modules) {
            $entry = $zip.GetEntry("payload/$name")
            if (!$entry) { throw "В предыдущем архиве отсутствует $name." }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $payload $name), $false)
        }
    } finally { $zip.Dispose() }
    $priorVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $payload $adapter)).Version
    if ($priorVersion -ge $expected) { throw "Версия $priorVersion должна быть старше выпуска $expected." }
    $oldManager = Join-Path $stage 'Manage-KRRebar.ps1'
    [IO.File]::Copy($manager, $oldManager, $false)
    return (& $oldManager -TestRoot $root -Action Install -RevitYear $year)
}

Invoke-KRSetupCheck Status
Assert-KRSetupCheck (!(Get-KRSetupRegistration).Installed) 'Пустой профиль без регистрации'
Invoke-KRSetupCheck Install
$current = Get-KRSetupRegistration
$dir = Join-Path $releases $current.VersionId
Assert-KRSetupCheck ($current.Installed -and !$current.PreviousId -and $current.Manifest -eq $manifest -and
    @(Get-ChildItem -LiteralPath $dir -File -Force).Count -eq 6) 'Первая установка, пять модулей и маркер выпуска'
foreach ($name in $modules) {
    $version = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $dir $name)).Version
    Assert-KRSetupCheck ($version -eq $expected) "$name версии $expected"
}
Invoke-KRSetupCheck Status
Invoke-KRSetupCheck Install
$again = Get-KRSetupRegistration
Assert-KRSetupCheck ($again.VersionId -ceq $current.VersionId -and !$again.PreviousId -and
    @(Get-ChildItem -LiteralPath $releases -Directory -Force).Count -eq 1) 'Повторная установка без дубликатов'
Invoke-KRSetupCheck Rollback -ExpectFailure

# Порча только тестовой копии. Ошибка должна блокировать удаление и сохранить все файлы.
$pdf = Join-Path $dir 'KR.Rebar.Pdf.exe'
$original = [IO.File]::ReadAllBytes($pdf)
try {
    [IO.File]::AppendAllText($pdf, 'integrity-test')
    Invoke-KRSetupCheck Uninstall -ExpectFailure
} finally { [IO.File]::WriteAllBytes($pdf, $original) }
Invoke-KRSetupCheck Uninstall
Assert-KRSetupCheck (!(Get-KRSetupRegistration).Installed -and ![IO.Directory]::Exists($dir)) 'Удаление первой установки'

[void][IO.Directory]::CreateDirectory($common)
$duplicate = Join-Path $common 'Duplicate.addin'
[IO.File]::WriteAllText($duplicate, '<AddInId>33A29403-6FBC-4A92-A616-BD7C48DB46AB</AddInId>')
try { Invoke-KRSetupCheck Install -ExpectFailure }
finally { [IO.File]::Delete($duplicate) }

$foreign = Join-Path $addins 'Other.addin'
$otherYear = Join-Path $root 'Roaming\Autodesk\Revit\Addins\2022\KR.Rebar.addin'
foreach ($file in $foreign, $otherYear) {
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $file))
    [IO.File]::WriteAllText($file, '<RevitAddIns/>')
}
if ($PreviousPackage) {
    $old = Install-KRPreviousPackage
    $oldXml = [IO.File]::ReadAllText($manifest)
    $lock = [IO.File]::Open($manifest, 'Open', 'Read', 'Read')
    try { Invoke-KRSetupCheck Install -ExpectFailure }
    finally { $lock.Dispose() }
    Assert-KRSetupCheck (![IO.Directory]::Exists($dir)) 'После отказа из-за занятого манифеста нет незарегистрированного комплекта'
    Invoke-KRSetupCheck Install
    $update = Get-KRSetupRegistration
    Assert-KRSetupCheck ($update.VersionId -ceq $current.VersionId -and $update.PreviousId -ceq $old.VersionId -and
        [IO.File]::ReadAllText($backup) -ceq $oldXml) 'Обновление с резервной копией прежнего манифеста'
    Invoke-KRSetupCheck Install
    Assert-KRSetupCheck ((Get-KRSetupRegistration).PreviousId -ceq $old.VersionId) 'Повтор обновления сохраняет откат'
    Invoke-KRSetupCheck Rollback
    $lock = [IO.File]::Open($manifest, 'Open', 'Read', 'Read')
    try { Invoke-KRSetupCheck Uninstall -ExpectFailure }
    finally { $lock.Dispose() }
    $back = Get-KRSetupRegistration
    Assert-KRSetupCheck ($back.VersionId -ceq $old.VersionId -and $back.PreviousId -ceq $current.VersionId -and
        [IO.File]::ReadAllText($manifest) -ceq $oldXml) 'Возврат предыдущей версии'
    Invoke-KRSetupCheck Rollback
    $restored = Get-KRSetupRegistration
    Assert-KRSetupCheck ($restored.VersionId -ceq $current.VersionId -and $restored.PreviousId -ceq $old.VersionId) 'Повторный откат к новому комплекту'
} else {
    Write-Warning 'Нет архива предыдущей версии. Проверки обновления и возврата пропущены. Укажите -PreviousPackage.'
    Invoke-KRSetupCheck Install
}
Invoke-KRSetupCheck Uninstall
$gone = Get-KRSetupRegistration
Assert-KRSetupCheck (!$gone.Installed -and !$gone.PreviousId -and ![IO.File]::Exists($backup) -and
    (![IO.Directory]::Exists($releases) -or @(Get-ChildItem -LiteralPath $releases -Force).Count -eq 0) -and
    [IO.File]::ReadAllText($foreign) -ceq '<RevitAddIns/>' -and [IO.File]::ReadAllText($otherYear) -ceq '<RevitAddIns/>') `
    'Удалены только тестовые выпуски Revit 2024. Сохранены чужая надстройка и регистрация Revit 2022'
Write-Host "PASS  Завершено запусков установщика в изолированном профиле $script:run"
