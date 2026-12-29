#if KR_REBAR_INTEGRATION_PROBE
#if KR_REBAR_TEST_FAULT
#error Build the probe without TestRollback. It injects failures at specific steps.
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace TrueBIM.Structures.Revit
{
    // Test-only command. No document is opened, created, saved or synchronized.
    [Transaction(TransactionMode.Manual)]
    public sealed class SlabProbe : IExternalCommand
    {
        private const string Caption = "TrueBIM · КР — проверка записи";
        private const string FileName = "KR-Rebar-Probe.rvt";
        private string stage;
        private long placementMs, repeatMs, updateMs;
        private double placementCommitMs, updateCommitMs;

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                stage = "подготовка";
                UIDocument ui = data.Application.ActiveUIDocument;
                Require(ui != null, "Откройте " + FileName + ".");
                Document doc = ui.Document;
                Require(!doc.IsFamilyDocument && !doc.IsWorkshared && !doc.IsModelInCloud && !doc.IsReadOnly &&
                    string.Equals(Path.GetFileName(doc.PathName), FileName, StringComparison.OrdinalIgnoreCase),
                    "Разрешена только отдельная тестовая копия " + FileName + " без совместной работы.");
                var selected = ui.Selection.GetElementIds();
                Require(selected.Count == 1, "Предварительно выберите одну тестовую плиту.");
                Floor floor = doc.GetElement(selected.Single()) as Floor;
                Require(floor != null, "Требуется перекрытие или фундаментная плита.");
                SlabSnapshot slab = SlabReader.Read(floor);
                Require(Math.Abs(slab.Length - 6000) < 0.001 && Math.Abs(slab.Width - 4000) < 0.001 &&
                    Math.Abs(slab.Thickness - 200) < 0.001 && slab.Opening == null,
                    "Требуется плита 6 000 × 4 000 × 200 мм без отверстий.");
                WriteState baseline = State(floor, 0);
                BarTypeSpec type = SlabReader.Types(doc).Where(t => t.Diameter >= 8 && t.Diameter <= 20)
                    .OrderBy(t => Math.Abs(t.Diameter - 12)).FirstOrDefault();
                Require(type != null, "Загрузите тип арматуры диаметром 8–20 мм, желательно 12 мм.");
                LayoutPlan first = Build(slab, type, 200);
                LayoutPlan next = Build(slab, type, 250);
                Require(first.Bars.Count == 100 && next.Bars.Count == 96, "Неверные контрольные количества.");

                if (TaskDialog.Show(Caption, "Только для тестовой копии " + FileName + ".\nТип — " + type.Name +
                    ".\nВременно создать 100 стержней, проверить повтор, замену, защиту правок и откат? " +
                    "Команда отменит группу изменений и не сохранит файл.",
                    TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No, TaskDialogResult.No)
                    != TaskDialogResult.Yes) return Result.Cancelled;

                var allBefore = AllRebarIds(doc);
                var schemasBefore = new HashSet<Guid>(floor.GetEntitySchemaGuids());
                using (var test = new TransactionGroup(doc, "TrueBIM · КР — тест с обязательным откатом"))
                {
                    Require(test.Start() == TransactionStatus.Started, "Не удалось открыть группу испытаний.");
                    try { Run(floor, slab, type, baseline, first, next); }
                    finally
                    {
                        RebarWriter.ProbeFail = false;
                        Require(test.RollBack() == TransactionStatus.RolledBack, "Нет подтверждения отката. Закройте файл без сохранения.");
                    }
                }
                stage = "проверка внешнего отката";
                Floor restored = doc.GetElement(slab.Key) as Floor;
                Require(restored != null && State(restored, 0).Fingerprint == baseline.Fingerprint &&
                        schemasBefore.SetEquals(restored.GetEntitySchemaGuids()) && allBefore.SetEquals(AllRebarIds(doc)),
                    "Изменились стержни или метки. Закройте файл без сохранения.");

                TaskDialog.Show(Caption, "PASS. Проверены 100 стержней (460 м), повтор без дублей, два сбоя записи, " +
                    "обновление до 96 стержней (436,8 м), защита ручной правки и внешний откат.\n" +
                    "Время вызова записи, мс. Размещение " + placementMs + ", повтор " + repeatMs +
                    ", обновление " + updateMs + ".\nИз них Commit и Assimilate, мс. Размещение " +
                    placementCommitMs.ToString("F1") + ", обновление " + updateCommitMs.ToString("F1") +
                    ".\nТип — " + type.Name + ". Тестовая модель не сохранена.");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = "Проверка TrueBIM · КР не пройдена. Этап — " + stage + ". " + ex.Message;
                return Result.Failed;
            }
        }

        private void Run(Floor floor, SlabSnapshot slab, BarTypeSpec type, WriteState baseline,
                         LayoutPlan first, LayoutPlan next)
        {
            stage = "откат неполного создания";
            CheckFault(floor, slab, first, baseline);
            stage = "размещение и сверка";
            placementMs = Apply(floor, slab, first, baseline);
            placementCommitMs = RebarWriter.LastCommitMilliseconds;
            WriteState placed = State(floor, 100);
            CheckActual(floor, slab, first, type, 100, 460000);

            stage = "повтор";
            repeatMs = Apply(floor, slab, first, placed);
            Require(RebarWriter.LastCommitMilliseconds == 0, "При повторе состоялась запись.");
            Require(placed.Fingerprint == State(floor, 100).Fingerprint, "Повтор изменил стержни или их идентификаторы.");
            stage = "откат неполного обновления";
            CheckFault(floor, slab, next, placed);
            CheckActual(floor, slab, first, type, 100, 460000);
            stage = "обновление";
            updateMs = Apply(floor, slab, next, placed);
            updateCommitMs = RebarWriter.LastCommitMilliseconds;
            WriteState updated = State(floor, 96);
            CheckActual(floor, slab, next, type, 96, 436800);
            Require(placed.IdByPath.Values.Intersect(updated.IdByPath.Values).Count() == 84,
                "Обновление должно оставить 84 исходных стержня, заменить 16 на 12.");

            stage = "ручная правка";
            Document doc = floor.Document;
            string uid = updated.IdByPath.Values.First();
            const string text = "TrueBIM · КР test";
            var parameter = doc.GetElement(uid).get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
            Require(parameter != null && !parameter.IsReadOnly, "Не удалось проверить изменение комментария.");
            using (var tx = new Transaction(doc, "Тест — ручной комментарий"))
            {
                Require(tx.Start() == TransactionStatus.Started, "Не удалось открыть тестовую транзакцию.");
                Require(parameter.Set(text), "Не удалось изменить комментарий.");
                Require(tx.Commit() == TransactionStatus.Committed, "Комментарий не записан.");
            }
            Require(!string.IsNullOrEmpty(RebarWriter.Inspect(floor).BlockReason), "Правка не обнаружена.");
            bool blocked = false;
            try { RebarWriter.Apply(floor, slab, first, updated); }
            catch (InvalidOperationException) { blocked = true; }
            Require(blocked && doc.GetElement(uid) != null &&
                doc.GetElement(uid).get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS).AsString() == text,
                "Не удалось защитить ручную правку.");
        }

        private static LayoutPlan Build(SlabSnapshot slab, BarTypeSpec type, double topStep)
        {
            var topX = new GridSpec(true, type, topStep, 100);
            var all = new GridSpec(true, type, 200, 100);
            var input = new SlabSettings(topX, all, all, all, 30, 30, 30, true, true, 0, 0, null, 100);
            LayoutPlan plan = SlabEngine.Build(slab, input, CancellationToken.None);
            Require(plan.IsValid, string.Join(" ", plan.Errors));
            return plan;
        }

        private static long Apply(Floor floor, SlabSnapshot slab, LayoutPlan plan, WriteState state)
        {
            var timer = Stopwatch.StartNew();
            RebarWriter.Apply(floor, slab, plan, state);
            return timer.ElapsedMilliseconds;
        }

        private static void CheckFault(Floor floor, SlabSnapshot slab, LayoutPlan plan, WriteState before)
        {
            bool injected = false;
            RebarWriter.ProbeFail = true;
            try { RebarWriter.Apply(floor, slab, plan, before); }
            catch (RebarWriter.SimulatedFailure) { injected = true; }
            finally { RebarWriter.ProbeFail = false; }
            Require(injected, "Тестовый сбой не произошёл.");
            Require(State(floor, before.OwnedCount).Fingerprint == before.Fingerprint,
                "Следы частичной записи или повреждение предыдущей раскладки.");
        }

        private static WriteState State(Floor floor, int expected)
        {
            WriteState s = RebarWriter.Inspect(floor);
            Require(string.IsNullOrEmpty(s.BlockReason), s.BlockReason);
            Require(s.OwnedCount == expected, "Ожидается стержней — " + expected + ", обнаружено " + s.OwnedCount + ".");
            return s;
        }

        private static HashSet<string> AllRebarIds(Document doc)
        {
            using (var collector = new FilteredElementCollector(doc))
                return new HashSet<string>(collector.OfClass(typeof(NativeBar)).Select(b => b.UniqueId));
        }

        private static XYZ AxisPoint(SlabSnapshot slab, PointMm point)
        {
            var p = slab.ToWorld(point);
            return new XYZ(p.X / 304.8, p.Y / 304.8, p.Z / 304.8);
        }

        private static void CheckActual(Floor floor, SlabSnapshot slab, LayoutPlan plan,
                                        BarTypeSpec type, int count, double expectedLength)
        {
            double length = 0;
            // A translation to the cover of a neighbouring host changes neither
            // length nor quantity. Match each physical axis exactly once, in either direction.
            var axes = plan.Bars.Select(p => new[] { AxisPoint(slab, p.Points[0]),
                                                    AxisPoint(slab, p.Points[1]) }).ToList();
            const double tolerance = 0.01 / 304.8;
            using (var host = RebarHostData.GetRebarHostData(floor))
            {
                var bars = host.GetRebarsInHost();
                Require(bars.Count == count, "Количество стержней по данным Revit не совпало.");
                foreach (NativeBar bar in bars)
                {
                    Require(bar.GetHostId() == floor.Id && bar.Quantity == 1 &&
                        bar.Document.GetElement(bar.GetTypeId()).UniqueId == type.Key, "Тип или привязка изменились.");
                    var curves = bar.GetTransformedCenterlineCurves(false, false, false,
                        MultiplanarOption.IncludeAllMultiplanarCurves, 0);
                    try
                    {
                        Require(curves.Count == 1 && curves[0] is Line, "Ожидался прямой стержень.");
                        XYZ a = curves[0].GetEndPoint(0), b = curves[0].GetEndPoint(1);
                        int match = axes.FindIndex(pair =>
                            (a.DistanceTo(pair[0]) <= tolerance && b.DistanceTo(pair[1]) <= tolerance) ||
                            (b.DistanceTo(pair[0]) <= tolerance && a.DistanceTo(pair[1]) <= tolerance));
                        Require(match >= 0, "Ось стержня " + bar.Id.NumericValue() + " не совпала с планом в пределах 0,01 мм.");
                        axes.RemoveAt(match);
                        length += UnitUtils.ConvertFromInternalUnits(curves[0].Length, UnitTypeId.Millimeters);
                    }
                    finally { foreach (Curve c in curves) c.Dispose(); }
                }
            }
            Require(axes.Count == 0, "В модели отсутствуют оси из плана.");
            Require(Math.Abs(length - expectedLength) < 0.1, "Суммарная длина осей отличается от ожидаемой.");
        }

        private static void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException(detail);
        }
    }
}
#endif
