#requires -Version 7.0
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateSet('question','observation','proposal','confirmed')][string]$Kind,
    [Parameter(Mandatory)][ValidatePattern('^[a-z0-9][a-z0-9-]{2,64}$')][string]$Topic,
    [Parameter(Mandatory)][ValidateSet('AR','KR','MEP','EL','General')][string]$Discipline,
    [Parameter(Mandatory)][string]$Scope,
    [Parameter(Mandatory)][string]$Subject,
    [Parameter(Mandatory)][string]$Purpose,
    [Parameter(Mandatory)][string]$Example,
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Text,
    [string]$DecidedBy,
    [string]$Check = 'Проверка в Revit не проводилась',
    [string]$Previous,
    [string]$Standard = 'W:\Shared\RevitPlugins\Standards'
)
$ErrorActionPreference = 'Stop'
foreach ($value in $Scope,$Subject,$Purpose,$Example,$Source,$Text,$Check) {
    if ([string]::IsNullOrWhiteSpace($value)) { throw 'Заполните назначение, основание, пример и область.' }
}
if ($Kind -eq 'confirmed' -and [string]::IsNullOrWhiteSpace($DecidedBy)) {
    throw 'Укажите автора подтверждения и проверяемый источник.'
}
$state = @{question='Открытый вопрос'; observation='Наблюдение'; proposal='Предложение'; confirmed='Подтверждено'}[$Kind]
$dir = if ($Kind -eq 'question') { 'questions' } else { 'decisions' }
$date = Get-Date -Format 'yyyy-MM-dd'
$folder = Join-Path $Standard $dir
$name = "$date-$Discipline-$Topic-$Kind.md"
$file = Join-Path $folder $name
$history = ''
if ($Previous) {
    if ($Previous -notmatch '^(questions|decisions)/[A-Za-z0-9-]+\.md$' -or
        !(Test-Path -LiteralPath (Join-Path $Standard $Previous) -PathType Leaf)) { throw 'Проверьте относительный путь к предыдущей записи.' }
    $history = "Предыдущая запись — [$Previous](../$Previous)"
}
if ($Kind -eq 'question' -and (Get-ChildItem -LiteralPath $folder -Filter "*-$Discipline-$Topic-question.md")) {
    throw 'Вопрос уже записан. Сверьте ответ и историю темы.'
}
$body = @"
# $Subject

$state · $date
Область — $Discipline / $Scope

## Назначение

$Purpose

## $state

$Text

## Контрольный пример

$Example

$Check

## Основание

$Source
$DecidedBy
$history
"@
if ($PSCmdlet.ShouldProcess($file, 'Добавить запись в рабочий стандарт')) {
    $stream = [IO.File]::Open($file, 'CreateNew', 'Write', 'None')
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes($body.TrimEnd() + [Environment]::NewLine)
        $stream.Write($bytes, 0, $bytes.Length)
    } finally { $stream.Dispose() }
    $file
} else { $body }
