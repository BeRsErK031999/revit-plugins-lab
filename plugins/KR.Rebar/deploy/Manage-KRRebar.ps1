#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Install','Rollback','Uninstall','Status')]
    [string]$Action,
    [string]$TestRoot,
    [ValidateSet('2022','2024')][string]$RevitYear
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$id = '33A29403-6FBC-4A92-A616-BD7C48DB46AB'
$className = 'KR.Rebar.Revit2024.App'
$package = Join-Path $PSScriptRoot 'payload'
$adapters = @('2022','2024' | Where-Object { [IO.File]::Exists((Join-Path $package "KR.Rebar.Revit$_.dll")) })
if ($adapters.Count -gt 1) { throw 'В распакованном комплекте смешаны версии Revit. Распакуйте один архив в пустую папку.' }
if ($adapters.Count -eq 1) {
    if ($RevitYear -and $RevitYear -ne $adapters[0]) { throw 'Год Revit не совпадает с версией комплекта.' }
    $RevitYear = $adapters[0]
} elseif (!$RevitYear -or $Action -eq 'Install') {
    throw 'Отсутствует библиотека KR.Rebar для Revit. Распакуйте архив целиком.'
}
$main = "KR.Rebar.Revit$RevitYear.dll"
$files = @('KR.Rebar.Core.dll', 'KR.Rebar.Slabs.dll', 'KR.Rebar.UI.dll', $main)
$pdf = 'KR.Rebar.Pdf.exe'
$marker = '.kr-rebar-release'
$utf8 = New-Object System.Text.UTF8Encoding($false)
$testing = $PSBoundParameters.ContainsKey('TestRoot')
if ($testing) {
    if ([string]::IsNullOrWhiteSpace($TestRoot)) { throw 'Пустой тестовый путь.' }
    $test = Get-Item -LiteralPath $TestRoot -Force
    if (!$test.PSIsContainer -or $test.Name -notmatch '^kr-test-[a-f0-9]{32}$' -or
        $test.Parent.Name -ne 'artifacts' -or ($test.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ![IO.File]::Exists((Join-Path $test.FullName '.kr-test-root'))) {
        throw 'Ожидается изолированный каталог проверки.'
    }
    $roaming = Join-Path $test.FullName 'Roaming'
    $local = Join-Path $test.FullName 'Local'
    $common = Join-Path $test.FullName 'Common'
} else {
    $roaming = [Environment]::GetFolderPath('ApplicationData')
    $local = [Environment]::GetFolderPath('LocalApplicationData')
    $common = [Environment]::GetFolderPath('CommonApplicationData')
}
$addinDir = Join-Path $roaming "Autodesk\Revit\Addins\$RevitYear"
$allUsers = Join-Path $common "Autodesk\Revit\Addins\$RevitYear"
$releases = Join-Path $local "KR.Rebar\Revit$RevitYear\Releases"
$manifest = Join-Path $addinDir 'KR.Rebar.addin'
$previous = Join-Path $addinDir 'KR.Rebar.previous'

function Assert-KRPhysical([string]$Path) {
    if (Test-Path -LiteralPath $Path) {
        $entry = Get-Item -LiteralPath $Path -Force
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Нельзя использовать ссылку или перенаправление: $Path"
        }
    }
}

function Get-KRReleaseId([string]$Directory) {
    Assert-KRPhysical $Directory
    $digest = ''
    $version = $null
    $items = $files
    if ([IO.File]::Exists((Join-Path $Directory $pdf))) { $items += $pdf }
    foreach ($name in $items) {
        $file = Join-Path $Directory $name
        Assert-KRPhysical $file
        if (![IO.File]::Exists($file)) { throw "Отсутствует $file" }
        $info = [Reflection.AssemblyName]::GetAssemblyName($file)
        if ($info.Name -cne [IO.Path]::GetFileNameWithoutExtension($name)) { throw "Неожиданное имя сборки $file" }
        if ($null -eq $version) { $version = $info.Version }
        elseif ($version -ne $info.Version) { throw 'Библиотеки KR.Rebar имеют разные версии.' }
        $digest += (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    }
    if ($version -ge [version]'0.2.0.0' -and $items -notcontains $pdf) { throw 'Отсутствует модуль PDF.' }
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = $sha.ComputeHash([Text.Encoding]::ASCII.GetBytes($digest))
        return ('v' + [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant())
    } finally { $sha.Dispose() }
}

function Get-KRManifestText([string]$ReleaseId) {
    $library = Join-Path (Join-Path $releases $ReleaseId) $main
    $xmlPath = [Security.SecurityElement]::Escape($library)
    # Одинаковая последовательность строк в Windows PowerShell и PowerShell 7.
    return (@(
        '<?xml version="1.0" encoding="utf-8"?>'
        '<RevitAddIns>'
        '  <AddIn Type="Application">'
        '    <Name>KR.Rebar</Name>'
        "    <Assembly>$xmlPath</Assembly>"
        "    <AddInId>$id</AddInId>"
        "    <FullClassName>$className</FullClassName>"
        '    <VendorId>KRBR</VendorId>'
        '    <VendorDescription>KR.Rebar</VendorDescription>'
        '  </AddIn>'
        '</RevitAddIns>'
    ) -join [Environment]::NewLine)
}

function Assert-KRRelease([string]$ReleaseId) {
    if ($ReleaseId -cnotmatch '^v[a-f0-9]{64}$') { throw 'Недопустимый идентификатор версии.' }
    $dir = Join-Path $releases $ReleaseId
    Assert-KRPhysical $dir
    $note = Join-Path $dir $marker
    Assert-KRPhysical $note
    if (![IO.File]::Exists($note) -or [IO.File]::ReadAllText($note) -cne "$id/$ReleaseId" -or
        (Get-KRReleaseId $dir) -cne $ReleaseId) {
        throw "Нельзя подтвердить целостность установленной версии $dir. Файлы оставлены на месте."
    }
}

function Read-KRManifest([string]$Path) {
    Assert-KRPhysical $Path
    if (!(Test-Path -LiteralPath $Path)) { return '' }
    $text = [IO.File]::ReadAllText($Path)
    # Из изменённого XML нельзя брать произвольные пути или команды.
    if ($text -cmatch ('\\(v[a-f0-9]{64})\\' + [regex]::Escape($main) + '</Assembly>')) {
        $release = $Matches[1]
        if ($text -ceq (Get-KRManifestText $release)) {
            Assert-KRRelease $release
            return $release
        }
    }
    throw "Посторонний или изменённый манифест: $Path. Изменения не внесены."
}

function Assert-KRRegistration {
    foreach ($folder in @($addinDir, $allUsers)) {
        if (![IO.Directory]::Exists($folder)) { continue }
        foreach ($candidate in Get-ChildItem -LiteralPath $folder -File -Force -Filter '*.addin') {
            if ($candidate.FullName -eq $manifest) { continue }
            $body = [IO.File]::ReadAllText($candidate.FullName)
            if ($candidate.Name -eq 'KR.Rebar.addin' -or $body -match [regex]::Escape($id) -or
                $body -match [regex]::Escape($className)) {
                throw "Обнаружена другая регистрация KR.Rebar: $($candidate.FullName). Она не изменена."
            }
        }
    }
}

function Remove-KRRelease([string]$ReleaseId) {
    # Удаляем по именам только файлы, для которых заново подтверждены путь и хеш.
    Assert-KRRelease $ReleaseId
    $dir = Join-Path $releases $ReleaseId
    foreach ($name in ($files + $pdf + $marker)) {
        $file = Join-Path $dir $name
        if ([IO.File]::Exists($file)) { Remove-Item -LiteralPath $file -Force }
    }
    if ([IO.Directory]::GetFileSystemEntries($dir).Length -eq 0) {
        [IO.Directory]::Delete($dir, $false)
    }
}

function New-KRRelease([string]$ReleaseId) {
    $target = Join-Path $releases $ReleaseId
    if (Test-Path -LiteralPath $target) {
        Assert-KRRelease $ReleaseId
        return
    }
    [void][IO.Directory]::CreateDirectory($releases)
    $tmp = Join-Path $releases ('.stage-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($tmp)
    try {
        $items = $files
        if ([IO.File]::Exists((Join-Path $package $pdf))) { $items += $pdf }
        foreach ($name in $items) {
            [IO.File]::Copy((Join-Path $package $name), (Join-Path $tmp $name), $false)
        }
        if ((Get-KRReleaseId $tmp) -cne $ReleaseId) { throw 'Изменился состав пакета.' }
        [IO.File]::WriteAllText((Join-Path $tmp $marker), "$id/$ReleaseId", $utf8)
        [IO.Directory]::Move($tmp, $target)
    } finally {
        if ([IO.Directory]::Exists($tmp)) {
            foreach ($name in ($files + $pdf + $marker)) {
                $part = Join-Path $tmp $name
                if ([IO.File]::Exists($part)) { Remove-Item -LiteralPath $part -Force }
            }
            [IO.Directory]::Delete($tmp, $false)
        }
    }
}

function Set-KRRelease([string]$Next, [string]$Active, [string]$Backup) {
    Assert-KRRelease $Next
    [void][IO.Directory]::CreateDirectory($addinDir)
    $tmp = Join-Path $addinDir ('KR.Rebar.' + [Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::WriteAllText($tmp, (Get-KRManifestText $Next), $utf8)
        if ((Read-KRManifest $manifest) -cne $Active -or (Read-KRManifest $previous) -cne $Backup) {
            throw 'За время операции изменилась регистрация. Установка прервана.'
        }
        # Манифест переключается только после копирования полного комплекта DLL.
        if ($Active) { [IO.File]::Replace($tmp, $manifest, $previous) }
        else { [IO.File]::Move($tmp, $manifest) }
    } finally {
        if ([IO.File]::Exists($tmp)) { Remove-Item -LiteralPath $tmp -Force }
    }
}

$mutex = New-Object System.Threading.Mutex($false, "Local\KRRebar-$id")
$locked = $false
try {
    try { $locked = $mutex.WaitOne(0) }
    catch [Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'Другая операция с KR.Rebar ещё выполняется.' }
    if (!$testing -and $Action -ne 'Status' -and (Get-Process -Name Revit -ErrorAction SilentlyContinue)) {
        throw 'Закройте Revit перед установкой, откатом или удалением.'
    }
    foreach ($anchor in @((Join-Path $local 'KR.Rebar'), (Join-Path $local "KR.Rebar\Revit$RevitYear"),
                          $releases, $addinDir)) { Assert-KRPhysical $anchor }
    $active = Read-KRManifest $manifest
    $backup = Read-KRManifest $previous
    if ($Action -eq 'Install' -or $Action -eq 'Rollback') {
        Assert-KRRegistration
        if (!$active -and $backup) { throw 'Отсутствует активный манифест при наличии резервного. Проверьте установку.' }
        if ($Action -eq 'Install') {
            $next = Get-KRReleaseId $package
        } else {
            if (!$backup) { throw 'Нет предыдущей версии KR.Rebar для возврата.' }
            $next = $backup
        }
        if ($next -cne $active) {
            $alreadyStaged = Test-Path -LiteralPath (Join-Path $releases $next)
            if ($Action -eq 'Install') { New-KRRelease $next }
            try { Set-KRRelease $next $active $backup }
            catch {
                $switchError = $_
                if (!$alreadyStaged -and $Action -eq 'Install') {
                    try {
                        if ((Read-KRManifest $manifest) -ceq $active -and
                            (Read-KRManifest $previous) -ceq $backup) { Remove-KRRelease $next }
                    } catch { Write-Warning "Нужно проверить неактивную копию $next. $_" }
                }
                throw $switchError
            }
            if ($backup -and $backup -cne $next -and $backup -cne $active) {
                try { Remove-KRRelease $backup }
                catch { Write-Warning "Активная версия обновлена. Не удалось убрать старую копию: $_" }
            }
        }
    } elseif ($Action -eq 'Uninstall') {
        if ($backup) { Remove-Item -LiteralPath $previous -Force }
        if ($active) { Remove-Item -LiteralPath $manifest -Force }
        if ($backup -and $backup -cne $active) { Remove-KRRelease $backup }
        if ($active) { Remove-KRRelease $active }
    }
    $active = Read-KRManifest $manifest
    $backup = Read-KRManifest $previous
    [PSCustomObject]@{
        Installed = [bool]$active
        RevitYear = $RevitYear
        Manifest = $manifest
        VersionId = $active
        PreviousId = $backup
    }
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
