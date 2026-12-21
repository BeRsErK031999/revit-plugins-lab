#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('AR','KR','MEP','EL','General')][string]$Discipline = 'General',
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Query,
    [string]$Library = 'Y:\01 - REVIT',
    [string]$Standard = 'W:\Shared\RevitPlugins\Standards',
    [string]$Fop,
    [string]$Survey,
    [string]$FamilyFolder,
    [switch]$AsObject
)
$ErrorActionPreference = 'Stop'
$gaps = [Collections.Generic.List[string]]::new()
function Find-SourceFiles([string]$Folder, [string]$Filter = '*', [switch]$Deep) {
    if (!(Test-Path -LiteralPath $Folder -PathType Container)) { $gaps.Add("Нет доступа к $Folder"); return }
    try {
        Get-ChildItem -LiteralPath $Folder -File -Filter $Filter -Recurse:$Deep |
            Where-Object FullName -NotMatch '[\\/](Archive|Архив)|\.\d{4}\.(rte|rfa)$'
    } catch { $gaps.Add($_.Exception.Message) }
}
function Read-Definitions([string]$File) {
    $rows = Get-Content -LiteralPath $File -Encoding utf8
    $header = @($rows -cmatch '^\*PARAM\t')
    if ($header.Count -ne 1) { throw 'Проверьте заголовок ФОП' }
    $columns = $header[0].Split([char]9)
    foreach ($key in 'GUID','NAME','DATATYPE','DESCRIPTION') {
        if ($key -notin $columns) { throw "Нет поля $key в ФОП" }
    }
    $records = @($rows -cmatch '^PARAM\t' | ConvertFrom-Csv -Delimiter ([char]9) -Header $columns)
    if (!$records.Count) { throw 'ФОП не содержит определений' }
    $seen = @{}
    foreach ($row in $records) {
        $id = ([guid]$row.GUID).ToString()
        if ($seen.ContainsKey($id)) { throw "Повтор GUID $id" }
        $seen[$id] = $true
        [pscustomobject]@{
            Name = $row.NAME; Guid = $id; DataType = $row.DATATYPE; Group = $row.GROUP
            Description = ($row.DESCRIPTION -replace '&#xD;?&#xA;?', [Environment]::NewLine)
        }
    }
}
function Get-FieldRules($Rules, $Fields) {
    foreach ($rule in $Rules) {
        $field = $Fields | Where-Object Key -EQ $rule.Key | Select-Object -First 1
        $rule | Select-Object *, @{Name='Field'; Expression={$field.Name}}
    }
}
$pattern = [regex]::Escape($Query)
$templates = [IO.Path]::Combine($Library, '02 - TEMPLATES')
$paths = @{ AR='АР'; KR='КР'; MEP='ОВиВК'; EL='ЭОМиСС' }
$templateRoot = if ($paths.ContainsKey($Discipline)) {
    [IO.Path]::Combine($templates, '00 - Шаблон - ' + $paths[$Discipline])
} else { $templates }
$fopCandidates = @(Find-SourceFiles ([IO.Path]::Combine($templates,'01 - ФОП')) 'ФОП_TrueBIM_v*.txt')
if (!$Fop -and $fopCandidates.Count -eq 1) { $Fop = $fopCandidates[0].FullName }
$definitions = @()
if ($Fop) {
    try { $definitions = @(Read-Definitions $Fop) } catch { $gaps.Add($_.Exception.Message) }
} else { $gaps.Add('Нет однозначной версии ФОП. Укажите -Fop по шаблону проекта.') }
$matchesByTopic = @($definitions | Where-Object { $_.Name -match $pattern -or $_.Description -match $pattern -or $_.Guid -match $pattern })
$docs = [IO.Path]::Combine($Standard,'sources.json')
$sources = @()
if (Test-Path -LiteralPath $docs) {
    $sources = @(Get-Content -LiteralPath $docs -Raw -Encoding utf8 | ConvertFrom-Json |
        Where-Object { $_.key -in @('BIM','BEP','EIR',$Discipline) })
} else { $gaps.Add("Нет реестра $docs") }
$notes = @(foreach ($dir in 'decisions','questions') {
    foreach ($file in (Find-SourceFiles ([IO.Path]::Combine($Standard,$dir)) '*.md')) {
        $body = Get-Content -LiteralPath $file.FullName -Raw -Encoding utf8
        if ($body -match $pattern -or $body -match "\b$Discipline\b" -or $body -match '(?m)^Область — General') {
            $file.FullName
        }
    }
})
$families = @(foreach ($year in 2017,2021) {
    $root = [IO.Path]::Combine($Library,"03 - FAMILIES $year")
    if ($FamilyFolder) {
        if ([IO.Path]::GetFileName($FamilyFolder) -ne $FamilyFolder -or $FamilyFolder -in '.','..') { throw 'Укажите имя папки первого уровня' }
        $folder = [IO.Path]::Combine($root,$FamilyFolder)
        $found = @(Find-SourceFiles $folder '*.rfa' -Deep | Where-Object Name -Match $pattern)
        [pscustomobject]@{ Library=$year; Count=$found.Count; First30=@($found | Select-Object -First 30 -ExpandProperty FullName) }
    } elseif (Test-Path -LiteralPath $root) {
        [pscustomobject]@{ Library=$year; Folders=@(Get-ChildItem -LiteralPath $root -Directory | Where-Object Name -Match $pattern | Select-Object -ExpandProperty Name) }
    } else { $gaps.Add("Нет доступа к $root") }
})
$inspect = $null
if ($Survey) {
    $data = Get-Content -LiteralPath $Survey -Raw -Encoding utf8 | ConvertFrom-Json
    if ($data.Schema -ne 1) { throw 'Неизвестный формат выгрузки' }
    $meta = Get-Content -LiteralPath (Join-Path (Split-Path -LiteralPath (Resolve-Path -LiteralPath $Survey).Path) 'source.json') -Raw | ConvertFrom-Json
    if (!(Test-Path -LiteralPath $meta.Source) -or (Get-FileHash -LiteralPath $meta.Source).Hash -ne $meta.Hash) {
        $gaps.Add('Исходник изменился или недоступен. Перепроверьте выгрузку.')
    }
    foreach ($gap in $data.Gaps) { $gaps.Add($gap) }
    $guids = @($matchesByTopic | Select-Object -ExpandProperty Guid)
    $hits = @($data.Parameters | Where-Object { $_.Name -match $pattern -or $_.Guid -in $guids })
    $ids = @($hits | Select-Object -ExpandProperty Id)
    foreach ($p in $hits) {
        if ($p.Guid -and $p.Guid -notin $definitions.Guid) { $gaps.Add("Вне выбранного ФОП: $($p.Name) $($p.Guid)") }
        if ($p.Name -in $definitions.Name -and $p.Guid -notin @($definitions | Where-Object Name -EQ $p.Name).Guid) {
            $gaps.Add("Совпадение имени без совпадения GUID: $($p.Name)")
        }
    }
    $usage = @(foreach ($s in $data.Schedules) {
        foreach ($part in 'Main','Embedded') {
            $def = $s.$part
            if (!$def) { continue }
            $fields = @($def.Fields | Where-Object {
                $_.Name -match $pattern -or $_.ColumnHeading -match $pattern -or $_.Guid -in $guids -or
                $_.ParameterId -in $ids -or @($_.Combined | Where-Object { $_.Guid -in $guids -or $_.Id -in $ids }).Count
            })
            if ($fields.Count -or $s.Name -match $pattern) {
                [pscustomobject]@{
                    Schedule=$s.Name; Id=$s.Id; Part=$part; Fields=$fields
                    IsItemized=$def.IsItemized; ShowGrandTotal=$def.ShowGrandTotal
                    Filters=@(Get-FieldRules $def.Filters $def.Fields)
                    Sort=@(Get-FieldRules $def.Sort $def.Fields)
                    VisibleCalculations=@($def.Fields | Where-Object { !$_.IsHidden -and $_.IsCalculatedField } |
                        Select-Object Key,Name,ColumnHeading,Display)
                }
            }
        }
    })
    $inspect = [ordered]@{ Source=$meta; Parameters=$hits; Schedules=$usage; FamilyTypes=$data.FamilyTypes
        Families=@($data.Families | Where-Object { $_.Name -match $pattern -or $_.Category -match $pattern }) }
}
$result = [pscustomobject]@{
    Discipline=$Discipline; Query=$Query; Sources=$sources; Notes=$notes
    Standards=@(Find-SourceFiles ([IO.Path]::Combine($Library,'01 - STANDARDS')) | Where-Object Name -Match $pattern | Select-Object -ExpandProperty FullName)
    Templates=@(Find-SourceFiles $templateRoot '*.rte' -Deep | Select-Object -ExpandProperty FullName)
    Fop=$Fop; Candidates=@($fopCandidates.FullName); Total=$definitions.Count
    AmbiguousNames=@($definitions | Group-Object Name | Where-Object Count -GT 1 | Select-Object -ExpandProperty Name)
    Parameters=$matchesByTopic; FamilyLibraries=$families; Survey=$inspect; Gaps=$gaps
}
if ($AsObject) { $result } else { $result | ConvertTo-Json -Depth 14 }
