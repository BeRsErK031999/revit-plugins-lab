#requires -Version 7.0
[CmdletBinding()]
param([string]$Base = 'origin/main', [string]$Root = (Resolve-Path "$PSScriptRoot/../..").Path)
$ErrorActionPreference = 'Stop'
function Invoke-RepoGit {
    $out = git -C $Root -c core.quotepath=false @args
    if ($LASTEXITCODE) { throw "Git failed: $args" }
    $out
}
$anchor = Invoke-RepoGit merge-base $Base HEAD
$app = 'plugins/truebim/src/TrueBIM.App'
$catalog = 'plugins/truebim/standards'
function Get-CommandClasses([string]$Body) {
    $pattern = '\bclass\s+(?<name>[A-Za-z_]\w*)\s*:\s*[^;{}]*?\bIExternalCommand\b'
    foreach ($m in [regex]::Matches($Body, $pattern)) { $m.Groups['name'].Value }
}
$changed = @(Invoke-RepoGit diff --name-only --no-renames $anchor '--' $app $catalog)
$changed += @(Invoke-RepoGit ls-files --others --exclude-standard '--' $app $catalog)
$before = @()
$after = @()
$checks = @()
$errors = [Collections.Generic.List[string]]::new()
foreach ($path in ($changed | Sort-Object -Unique)) {
    $local = Join-Path $Root $path
    if ($path -like "$app/*.cs") {
        if (Invoke-RepoGit ls-tree --name-only $anchor '--' $path) {
            $before += @(Get-CommandClasses ((Invoke-RepoGit show "${anchor}:$path") -join [Environment]::NewLine))
        }
        if (Test-Path -LiteralPath $local) {
            $after += @(Get-CommandClasses (Get-Content -LiteralPath $local -Raw))
        }
    }
    if ($path -like "$catalog/*.json") {
        $checks += [IO.Path]::GetFileNameWithoutExtension($path)
    }
}
$new = @($after | Where-Object { $_ -cnotin $before })
$checks = @(($checks + $new) | Sort-Object -Unique)
$catalogRoot = Join-Path $Root $catalog
$records = if (Test-Path -LiteralPath $catalogRoot) { Get-ChildItem -LiteralPath $catalogRoot -Recurse -Filter '*.json' -File }
foreach ($name in $checks) {
    $rows = @($records | Where-Object BaseName -CEQ $name)
    if ($rows.Count -ne 1) { $errors.Add("$name — нужна одна карточка в $catalog/<group>/$name.json"); continue }
    $file = $rows[0]
    $group = $file.Directory.Name
    if ($group -cnotin 'common','experimental','project' -or $file.Directory.Parent.FullName -ne $catalogRoot) {
        $errors.Add("$name — неверная группа")
    }
    $raw = Get-Content -LiteralPath $file.FullName -Raw
    if ($raw -match 'docs\.google\.com|[A-Za-z]:[\\/]|\\\\[^\\]+\\|(?i)\.(rvt|rte|rfa)\b') {
        $errors.Add("$name — уберите внутренние ссылки, адреса и модели")
    }
    $entry = $raw | ConvertFrom-Json
    foreach ($k in 'purpose','discipline','analogue','scope','parameters','reason','check') {
        if ($entry.$k -isnot [string] -or [string]::IsNullOrWhiteSpace($entry.$k) -or $entry.$k -match '^(TODO|TBD|\.{3})') {
            $errors.Add("$name — заполните $k")
        }
    }
    if ($entry.parameters -cnotin 'none','existing','project','new-shared') { $errors.Add("$name — режим параметров") }
    if ($entry.parameters -eq 'new-shared') {
        $date = [datetime]::MinValue
        if ($entry.approvedBy -cne 'olenigeni' -or
            ![datetime]::TryParseExact([string]$entry.approvedOn, 'yyyy-MM-dd', [cultureinfo]::InvariantCulture,
                [Globalization.DateTimeStyles]::None, [ref]$date)) {
            $errors.Add("$name — нет сведений о согласовании с Александром")
        }
    }
    if ($entry.globalTemplateChange -isnot [bool] -or $entry.globalTemplateChange -ne ($group -eq 'experimental')) {
        $errors.Add("$name — проверьте влияние на общий шаблон и категорию")
    }
    $ribbon = Get-Content -LiteralPath (Join-Path $Root "$app/TrueBimRibbonButtonDefinition.cs") -Raw
    if ($ribbon -cnotmatch ('\b' + [regex]::Escape($name) + '\b')) { $errors.Add("$name — нет в каталоге ленты") }
}
if ($errors.Count) { throw ($errors -join [Environment]::NewLine) }
Write-Host "New commands: $($new.Count). Records checked: $($checks.Count)."
