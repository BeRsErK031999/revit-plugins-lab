#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ("truebim-check-" + [guid]::NewGuid().ToString('N'))
function Assert-Condition($ok, [string]$message) {
    if (!$ok) { throw $message }
}
function Expect-Failure([scriptblock]$Operation, [string]$Message) {
    try { & $Operation } catch {
        if ($_.Exception.Message -match $Message) { return }
        throw
    }
    throw "Expected error: $Message"
}
$catalog = Join-Path $root 'plugins/truebim/standards'
$app = Join-Path $root 'plugins/truebim/src/TrueBIM.App'
$templates = Join-Path $root '02 - TEMPLATES'
try {
    foreach ($dir in "$catalog/common","$catalog/experimental","$catalog/project",$app,
        "$templates/01 - ФОП","$templates/00 - Шаблон - ОВиВК","$root/01 - STANDARDS",
        "$root/decisions","$root/questions","$root/03 - FAMILIES 2017/Pipes","$root/03 - FAMILIES 2021/Pipes") {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    '[]' | Set-Content "$root/sources.json"
    'Область — General / Общие правила' | Set-Content "$root/decisions/common.md"
    $guid = [guid]::NewGuid()
    $other = [guid]::NewGuid()
    $fop = "$templates/01 - ФОП/ФОП_TrueBIM_v1.txt"
    @('*PARAM|GUID|NAME|DATATYPE|DESCRIPTION',
        "PARAM|$guid|Length|LENGTH|First&#xD&#xASecond",
        "PARAM|$other|Length|TEXT|Label") -replace '\|', ([char]9) | Set-Content $fop -Encoding unicode
    foreach ($year in 2017,2021) { 'sample' | Set-Content "$root/03 - FAMILIES $year/Pipes/Length.rfa" }
    $fake = @{
        Schema=1; Parameters=@(@{Id=42; Name='Length'; Guid=[guid]::NewGuid()})
        Schedules=@(@{Name='Table'; Id=11; Main=@{
            Fields=@(@{Name='Calculated'; Key=1; IsCalculatedField=$true; ParameterId=-1},
                @{Name='Joined'; Key=2; ParameterId=-1; Combined=@(@{Id=42})})
            Filters=@(@{Key=1; Kind='Equal'; Value=0})
            Sort=@(@{Key=2; Order='Ascending'})
        }})
        Gaps=@()
    }
    $fake | ConvertTo-Json -Depth 10 | Set-Content "$root/survey.json"
    @{Source=$fop; Hash=(Get-FileHash $fop).Hash} | ConvertTo-Json | Set-Content "$root/source.json"
    $argsForQuery = @{Library=$root; Standard=$root; Survey="$root/survey.json"; Discipline='MEP'; AsObject=$true; FamilyFolder='Pipes'}
    $ctx = & "$PSScriptRoot/Get-TrueBimContext.ps1" @argsForQuery -Query Length
    Assert-Condition ($ctx.Parameters.Count -eq 2 -and $ctx.AmbiguousNames[0] -eq 'Length') 'Duplicate lost'
    Assert-Condition ($ctx.Parameters[0].Description.Contains([Environment]::NewLine)) 'Comment not decoded'
    Assert-Condition ($ctx.FamilyLibraries[0].Count -eq 1 -and $ctx.FamilyLibraries[1].Count -eq 1) 'Libraries merged'
    Assert-Condition ($ctx.Survey.Schedules[0].Fields[0].Name -eq 'Joined') 'Combined field missed'
    Assert-Condition ($ctx.Notes.Count -eq 1) 'Common note missed'
    Assert-Condition ($ctx.Survey.Schedules[0].Filters[0].Field -eq 'Calculated') 'Filter field missed'
    Assert-Condition ($ctx.Survey.Schedules[0].Sort[0].Field -eq 'Joined') 'Sort field missed'
    Assert-Condition ($ctx.Survey.Schedules[0].VisibleCalculations[0].Key -eq 1) 'Calculated field missed'
    Assert-Condition ($ctx.Gaps -match 'GUID') 'GUID collision missed'
    $empty = & "$PSScriptRoot/Get-TrueBimContext.ps1" @argsForQuery -Query Missing
    Assert-Condition (!$empty.Survey.Schedules.Count) 'Null GUID matched unrelated field'
    Copy-Item $fop "$templates/01 - ФОП/ФОП_TrueBIM_v2.txt"
    $ambiguous = & "$PSScriptRoot/Get-TrueBimContext.ps1" @argsForQuery -Query Length
    Assert-Condition (!$ambiguous.Fop -and $ambiguous.Gaps -match 'версии') 'Chose FOP silently'

    $note = @{Standard=$root; Discipline='MEP'; Topic='sample-length'; Scope='One test'; Purpose='Test';
        Subject='Length'; Example='100'; Text='Sample'; Source='Test'}
    $file = & "$PSScriptRoot/Add-StandardNote.ps1" @note -Kind question
    Expect-Failure { & "$PSScriptRoot/Add-StandardNote.ps1" @note -Kind question } 'уже записан'
    Expect-Failure { & "$PSScriptRoot/Add-StandardNote.ps1" @note -Kind confirmed } 'автора'
    $previous = 'questions/' + [IO.Path]::GetFileName($file)
    $answer = & "$PSScriptRoot/Add-StandardNote.ps1" @note -Kind confirmed -DecidedBy Tester -Previous $previous
    Assert-Condition ((Get-Content $answer -Raw).Contains($previous)) 'Lost history'

    git -C $root init -q
    'class Previous : IExternalCommand {}' | Set-Content "$app/Old.cs"
    git -C $root add plugins
    git -C $root -c user.name=Tester -c user.email=test@example.invalid -c commit.gpgsign=false commit -qm base
    if ($LASTEXITCODE) { throw 'Fixture creation failed' }
    'class NextCommand : Autodesk.Revit.UI.IExternalCommand {}' | Add-Content "$app/Old.cs"
    'nameof(NextCommand)' | Set-Content "$app/TrueBimRibbonButtonDefinition.cs"
    $test = { & "$PSScriptRoot/Test-NewCommands.ps1" -Root $root -Base HEAD }
    Expect-Failure $test 'NextCommand'
    $record = @{purpose='Test';discipline='AR';analogue='A';scope='Selected';parameters='new-shared';
        reason='Test';check='Example';globalTemplateChange=$false}
    $card = "$catalog/project/NextCommand.json"
    $record | ConvertTo-Json | Set-Content $card
    Expect-Failure $test 'Александром'
    $record.parameters='existing'
    $record | ConvertTo-Json | Set-Content $card
    & $test
    Copy-Item $card "$catalog/common/NextCommand.json"
    Expect-Failure $test 'одна карточка'
    Write-Host 'Standards tests passed.'
}
finally {
    $tmp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if ([IO.Path]::GetFullPath($root).StartsWith($tmp) -and (Split-Path $root -Leaf) -match '^truebim-check-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
