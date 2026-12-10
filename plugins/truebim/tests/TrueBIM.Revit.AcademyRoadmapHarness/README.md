# Нативная проверка команд каталога Академии

**Статус на 10 декабря 2026 года — собрано, полный прогон отложен.** Стенд предназначен для отдельного экземпляра Revit 2024 под Windows. Он открывает установленные команды через интерфейс Revit, заполняет формы и проверяет результат в тестовом документе. Проект собирается отдельно от `TrueBIM.sln` и установщиков.

## Сборка

Из каталога стенда при наличии .NET SDK, reference assemblies .NET Framework 4.8 и установленного Revit 2024:

```powershell
dotnet build AcademyRoadmapAcceptance.csproj -c Release
```

MSBuild берёт RevitAPI, RevitAPIUI и AdWindows из каталога установки Autodesk в Program Files. Для другой установки укажите `-p:RevitDir="путь к Revit 2024"`. Выходной файл — `bin/Release/net48/AcademyRoadmapAcceptance.dll`.

## Рабочая папка

Для каждого запуска подготовьте новый каталог вне репозитория. Все пути ниже отсчитываются от него.

| Путь | Содержимое |
| --- | --- |
| `.academy-roadmap-qa` | Пустой файл, обозначающий выделенную тестовую папку |
| `Controller/` | DLL стенда и поставляемый рядом `AcademyRoadmapAcceptance.addin`. Поле Assembly в манифесте указывает на DLL относительно этого файла |
| `Controller/target-pid.txt` | Десятичный PID выделенного экземпляра Revit 2024 |
| `Addins/2024/` | Манифесты проверяемых пакетов `TrueBIM.Catalog.<команда>.addin`. Каждый указывает на соответствующую `TrueBIM.Catalog.<команда>/TrueBIM.Catalog.<команда>.dll`. Скопируйте полные папки пакетов с зависимостями |
| `Templates/` | Метрический проектный шаблон Revit 2024 как `Default_M_ENU.rte`. Семейства-шаблоны той же версии — `Metric Generic Model.rft` и `Metric Detail Item.rft` |
| `EngineeringUI/worksets.csv` | Скопируйте [worksets.csv](fixtures/worksets.csv). Проект, помещения, перекрытия, инженерные элементы и семейства Engineering создаёт сам |
| `StructureQA/StructureQA.rvt` | Изолированная модель с арматурой, у которой пусты комментарии, и набором на 2–40 позиций. Для плит нужна одна армируемая плита с маркой `QA-SLAB`, прямым краем и отверстием, видимая на плане своего уровня |
| `StructureQA/QA-node.rvt` | Модель с обрезанным планом «Узел 1», видимой арматурой, марками, деталями обрывов и стилями размеров для оформления горизонтального узла |
| `StructureQA/Panels.rvt` | Модель со стенами и панелями, пригодными для команды «Маркировать» на вкладке «Вернадского». В выделенной сессии должен быть доступен соответствующий плагин |
| `StructureQA/sample-slab-zones.json` | Скопируйте [пример с двумя контурами](../../../../docs/IsoFieldRebar/examples/sample-slab-zones.json). Проверяется импорт и число контуров в предпросмотре |
| `DocumentationInputs/ParameterAudit/` | `WallAudit.rvt` с двумя или более стенами без параметра `QA_REQUIRED_MISSING` и [rules.csv](fixtures/rules.csv). Этот RVT используется также для калькулятора падения напряжения |
| `DocumentationInputs/ClashReport/WallPair.rvt` | Модель как минимум с двумя стенами. При подготовке стенд генерирует проверочный CSV по ID двух существующих стен |
| `DocumentationInputs/Sheets/Sheets.rvt` | Модель минимум с тремя листами для перенумерации и стенами для разбиения тестовой спецификации на два сегмента |
| `DocumentationInputs/CollapseScheduleColumns/SteelSchedule.rvt` | Спецификация «Арматура • Ведомость расхода стали ППП». Поле «Р • ИА • Вр-I ⌀3» пустое, а «Р • ИА • А500 ⌀10» содержит расход |
| `DocumentationInputs/Tep/` | `Host.rvt` с загруженными источниками Б1, Б2 и СТЛБ под соответствующими названиями, помещениями и зонами, а также совместимый `tep-input.xlsx`. Связи должны открываться из тестовой копии |

Используйте копии моделей и их связей. Стенд открывает рабочий RVT с уникальным именем рядом с входным файлом. Для workshared RVT он сначала открывает модель с `DetachAndDiscardWorksets`, проверяет отключение worksharing, сохраняет отдельный RVT и активирует именно эту копию. Случай «Рабочие наборы» отдельно включает worksharing в новом проекте, созданном тестом Engineering.

## Запуск в тестовом профиле

Используйте **отдельный тестовый профиль Windows/Revit**. Некоторые команды при закрытии окна сохраняют выбранные параметры в профиле пользователя. Откройте сеанс без рабочих проектов, с копиями входных моделей и отдельной папкой этого прогона.

Обычный запуск из PowerShell видит манифест при старте Revit. В следующем примере `$run` — уже подготовленная абсолютная папка прогона с `.academy-roadmap-qa`, `Controller` и входами. Все команды выполняются в тестовом профиле. Укажите путь к EXE своей установки.

```powershell
$run = (Resolve-Path '.\AcademyQaRun').Path
$controller = Join-Path $run 'Controller'
$assembly = (Resolve-Path (Join-Path $controller 'AcademyRoadmapAcceptance.dll')).Path
[xml]$addin = Get-Content -Raw -LiteralPath (Join-Path $controller 'AcademyRoadmapAcceptance.addin')
$addin.RevitAddIns.AddIn.Assembly = $assembly

$addinDirectory = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2024'
New-Item -ItemType Directory -Force -Path $addinDirectory | Out-Null
$manifest = Join-Path $addinDirectory ('AcademyRoadmapQA-' + [guid]::NewGuid().ToString('N') + '.addin')
$addin.Save($manifest)
$revitExe = Join-Path $env:ProgramW6432 'Autodesk\Revit 2024\Revit.exe'
$qaRevit = Start-Process -FilePath $revitExe -PassThru
[IO.File]::WriteAllText((Join-Path $controller 'target-pid.txt'), [string]$qaRevit.Id)
```

Запишите PID сразу после старта процесса, до вызова Revit обработчика `OnStartup`. Подключение подтверждает новый `Controller/started.txt` с тем же PID. Если обработчик прочитал файл раньше записи PID, закройте выделенную сессию и повторите запуск с уже подготовленным манифестом и новой записью PID. При динамической загрузке тестовым Revit-хостом сначала запишите текущий PID, затем загрузите `Controller/AcademyRoadmapAcceptance.addin` штатным `UIApplication.LoadAddIn`. Обычные запросы Revit подтверждает оператор.

После выхода из тестового экземпляра удалите только созданный скриптом манифест, используя сохранённое значение `$manifest` в той же консоли:

```powershell
if ($qaRevit.HasExited -and (Test-Path -LiteralPath $manifest)) {
    Remove-Item -LiteralPath $manifest
}
```

## Маркеры и результаты

1. Проверьте PID в `Controller/started.txt` после запуска выделенной сессии.
2. Создайте пустой файл `engineering.start`, `structure.start` или `documentation.start` в `Controller/` для нужной группы. Запускайте по одной группе и дождитесь её `DONE`. Перед повторной попыткой подготовки Engineering после `PREPARE_ERROR` обновите время записи `engineering.start`. Для полного повторного прогона используйте новую папку и процесс.
3. Engineering и Structure пишут в `EngineeringUI/report.txt` и `StructureQA/report.txt`. Documentation пишет в `Controller/documentation.log` и проверяет экспортированные листы Excel. Для каждой команды читайте её запись `PASS`, `LIMIT`, `ERROR`, `FAIL` или `TIMEOUT` и измеренный результат. `DONE` обозначает окончание обхода. Для выбора ребра плиты может потребоваться щелчок оператора по указанному ребру в активной тестовой модели.

**Охват:** Engineering — 12 сценариев от разделения эскиза до ведомости отделки, Structure — 8 сценариев армирования, оформления узла и маркировки панелей, Documentation — 7 сценариев расчётов, отчётов, листов и спецификаций. Для приёмки конкретной сборки используйте её собственные журналы нативного прогона.
