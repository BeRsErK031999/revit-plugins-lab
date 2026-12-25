using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using TrueBIM.Structures.Core;
using Layer = Autodesk.Revit.DB.Structure.AreaReinforcementLayerType;
using BuiltIn = Autodesk.Revit.DB.BuiltInParameter;

namespace TrueBIM.Structures.Revit.Area
{
    [Transaction(TransactionMode.Manual)]
    public sealed class AreaCommand : IExternalCommand
    {
        internal static void RequireTypes(int bars, int systems)
        {
            if (bars > 0 && systems > 0) return;
            throw new InvalidOperationException("Перед выбором плиты загрузите в проект " +
                (bars == 0 && systems == 0 ? "тип стержня (RebarBarType) и тип системы (AreaReinforcementType)." :
                bars == 0 ? "тип арматурного стержня (RebarBarType)." :
                "тип системы армирования по площади (AreaReinforcementType). Для отдельных стержней откройте «Сетки плиты и торцы»."));
        }

        private sealed class Filter : ISelectionFilter
        {
            public bool AllowElement(Element item) { return item is Floor; }
            public bool AllowReference(Reference r, XYZ p) { return false; }
        }

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                var app = data.Application;
                var ui = app.ActiveUIDocument;
                if (ui == null || ui.Document.IsFamilyDocument || ui.Document.IsLinked || ui.Document.IsReadOnly)
                    throw new InvalidOperationException("Откройте редактируемый проект с несущей плитой.");
                if (App.Active != null || AtomicUpdate.IsPending)
                    throw new InvalidOperationException("Завершите редактирование отдельных стержней и закройте окно плиты.");
                var doc = ui.Document;
                var types = SlabReader.Types(doc);
                var systems = new List<AreaChoice>();
                using (var collector = new FilteredElementCollector(doc))
                {
                    foreach (AreaReinforcementType type in collector.OfClass(typeof(AreaReinforcementType)).WhereElementIsElementType())
                        systems.Add(new AreaChoice(((Element)type).Name, type.UniqueId));
                }
                RequireTypes(types.Count, systems.Count);
                var selection = ui.Selection.GetElementIds();
                if (selection.Count > 1) throw new InvalidOperationException("Выберите только одну плиту.");
                var id = selection.Count == 1 ? selection.First() :
                    ui.Selection.PickObject(ObjectType.Element, new Filter(), "Выберите плиту без армирования").ElementId;
                var floor = doc.GetElement(id) as Floor;
                var slab = SlabReader.Read(floor);
                if (!slab.IsRectangular)
                    throw new InvalidOperationException("Для многоугольной плиты используйте команду «Сетки плиты и торцы». Система по площади доступна для прямоугольника.");
                RequireEmpty(floor);
                var raw = SlabReader.Covers(floor);
                if (raw.Any(c => !c.HasValue || !(c.Value >= 0)))
                    throw new InvalidOperationException("Уточните единые защитные слои верхней, нижней и боковых граней плиты.");
                var cover = raw.Select(c => c.Value).ToArray();
                systems.Sort((x, y) => string.Compare(x.Name, y.Name, StringComparison.CurrentCulture));
                AreaRequest request = null;
                AreaLayout approved = null;
                string problem = null;
                while (true)
                {
                    var window = new AreaWindow(slab, cover, systems, types, request, approved, problem);
                    new WindowInteropHelper(window).Owner = app.MainWindowHandle;
                    if (window.ShowDialog() != true) return Result.Cancelled;
                    floor = VerifyHost(app, doc, slab, raw);
                    if (window.Accepted)
                    {
                        if (approved == null || request != window.Request)
                            throw new InvalidOperationException("Повторите предпросмотр.");
                        break;
                    }
                    request = window.Request;
                    approved = null;
                    problem = null;
                    try
                    {
                        approved = Preview(floor, slab, request, cover);
                    }
                    catch (PreviewRejected ex) { problem = ex.Message; Log.Error("area-preview", ex.InnerException); }
                    // A preview never licenses a write. Reacquire the host after rollback
                    // and check the same snapshot both here and after closing the dialog.
                    VerifyHost(app, doc, slab, raw);
                    Log.Write("area-preview", "rolled-back bars=" + (approved == null ? 0 : approved.Plan.Bars.Count));
                }

                PlaceApproved(floor, slab, request, cover, approved);
                Log.Write("area", "created bars=" + approved.Plan.Bars.Count);
                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
            catch (Exception ex)
            {
                Log.Error("area", ex);
                message = "Не удалось создать армирование по площади. " + ex.Message;
                return Result.Failed;
            }
        }

        private static void PlaceApproved(Floor floor, SlabSnapshot slab, AreaRequest request,
            double[] cover, AreaLayout approved)
        {
            if (approved == null || floor.UniqueId != slab.Key || approved.Plan.HostKey != slab.Key)
                throw new InvalidOperationException("Проверьте область заново на выбранной плите.");
            RequireEmpty(floor);
            request.Check(slab, cover);
            var doc = floor.Document;
            ElementId created = null;
            Action verify = delegate
            {
                var area = doc.GetElement(created) as AreaReinforcement;
                approved.Compare(Read(area, floor, slab, request, cover));
            };
            new AtomicUpdate().Run(doc, delegate
            {
                var area = Make(floor, slab, request);
                created = area.Id;
                approved.Compare(Read(area, floor, slab, request, cover));
            }, delegate { }, verify);
        }

        private sealed class PreviewRejected : Exception
        {
            internal PreviewRejected(Exception cause) : base(cause.Message, cause) { }
        }

        private static AreaLayout Preview(Floor floor, SlabSnapshot slab, AreaRequest request, double[] cover)
        {
            request.Check(slab, cover);
            using (var trial = new Transaction(floor.Document, "TrueBIM · КР — проверка области без сохранения"))
            {
                if (trial.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit не начал проверку.");
                try
                {
                    using (var options = trial.GetFailureHandlingOptions())
                    {
                        options.SetClearAfterRollback(true);
                        options.SetForcedModalHandling(true);
                        trial.SetFailureHandlingOptions(options);
                    }
                    try
                    {
                        var area = Make(floor, slab, request);
                        return Read(area, floor, slab, request, cover);
                    }
                    // Only recover from correctable inputs. A failed regeneration is
                    // fatal to this command. Do not query the document on that path.
                    catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException) { throw; }
                    catch (Autodesk.Revit.Exceptions.ArgumentException ex) { throw new PreviewRejected(ex); }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException ex) { throw new PreviewRejected(ex); }
                    catch (InvalidOperationException ex) { throw new PreviewRejected(ex); }
                }
                finally
                {
                    if (trial.RollBack() != TransactionStatus.RolledBack || trial.GetStatus() != TransactionStatus.RolledBack)
                        throw new InvalidOperationException("Revit не подтвердил откат проверки. Проверьте проект.");
                }
            }
        }

        private static Floor VerifyHost(UIApplication app, Document doc, SlabSnapshot expected, double?[] cover)
        {
            var ui = app.ActiveUIDocument;
            if (ui == null || !doc.IsValidObject || !doc.Equals(ui.Document) || doc.IsReadOnly || doc.IsModifiable)
                throw new InvalidOperationException("Исходный проект недоступен для этой команды.");
            var floor = doc.GetElement(expected.Key) as Floor;
            if (floor == null) throw new InvalidOperationException("Плита отсутствует. Повторите выбор.");
            RequireEmpty(floor);
            var actual = SlabReader.Read(floor);
            const string changed = "Изменилась геометрия плиты или защитный слой. Откройте настройки заново.";
            if (!actual.IsRectangular || actual.Name != expected.Name || !actual.Origin.Equals(expected.Origin) ||
                !actual.AxisX.Equals(expected.AxisX) || !actual.AxisY.Equals(expected.AxisY) ||
                actual.Thickness != expected.Thickness || actual.Contours.Count != expected.Contours.Count ||
                !SlabReader.Covers(floor).SequenceEqual(cover)) throw new InvalidOperationException(changed);
            for (int i = 0; i < actual.Contours.Count; i++)
            {
                var a = actual.Contours[i]; var b = expected.Contours[i];
                if (a.X0 != b.X0 || a.Y0 != b.Y0 || a.X1 != b.X1 || a.Y1 != b.Y1)
                    throw new InvalidOperationException(changed);
            }
            return floor;
        }

        private static void RequireEmpty(Floor floor)
        {
            var state = RebarWriter.Inspect(floor);
            if (!string.IsNullOrEmpty(state.BlockReason)) throw new InvalidOperationException(state.BlockReason);
            if (state.OwnedCount > 0) throw new InvalidOperationException(
                "На плите уже есть стержни TrueBIM · КР. Система по площади создаётся только на свободной плите.");
        }

        private static readonly Layer[] Layers = { Layer.TopOrFrontMajor, Layer.TopOrFrontMinor,
            Layer.BottomOrBackMajor, Layer.BottomOrBackMinor };
        private static readonly BuiltIn[] TypeIds = { BuiltIn.REBAR_SYSTEM_BAR_TYPE_TOP_DIR_1, BuiltIn.REBAR_SYSTEM_BAR_TYPE_TOP_DIR_2,
            BuiltIn.REBAR_SYSTEM_BAR_TYPE_BOTTOM_DIR_1, BuiltIn.REBAR_SYSTEM_BAR_TYPE_BOTTOM_DIR_2 };
        private static readonly BuiltIn[] GenericTypeIds = { BuiltIn.REBAR_SYSTEM_BAR_TYPE_TOP_DIR_1_GENERIC, BuiltIn.REBAR_SYSTEM_BAR_TYPE_TOP_DIR_2_GENERIC,
            BuiltIn.REBAR_SYSTEM_BAR_TYPE_BOTTOM_DIR_1_GENERIC, BuiltIn.REBAR_SYSTEM_BAR_TYPE_BOTTOM_DIR_2_GENERIC };
        private static readonly BuiltIn[] Steps = { BuiltIn.REBAR_SYSTEM_SPACING_TOP_DIR_1, BuiltIn.REBAR_SYSTEM_SPACING_TOP_DIR_2,
            BuiltIn.REBAR_SYSTEM_SPACING_BOTTOM_DIR_1, BuiltIn.REBAR_SYSTEM_SPACING_BOTTOM_DIR_2 };
        private static readonly BuiltIn[] GenericSteps = { BuiltIn.REBAR_SYSTEM_SPACING_TOP_DIR_1_GENERIC, BuiltIn.REBAR_SYSTEM_SPACING_TOP_DIR_2_GENERIC,
            BuiltIn.REBAR_SYSTEM_SPACING_BOTTOM_DIR_1_GENERIC, BuiltIn.REBAR_SYSTEM_SPACING_BOTTOM_DIR_2_GENERIC };

        private static Parameter ParameterOf(AreaReinforcement system, BuiltIn id, BuiltIn generic)
        {
            var direct = system.get_Parameter(id);
            if (direct != null && !direct.IsReadOnly) return direct;
            return system.get_Parameter(generic) ?? direct;
        }

        private static AreaReinforcement Make(Floor floor, SlabSnapshot slab, AreaRequest request)
        {
            var doc = floor.Document;
            var axis = request.MajorX ? slab.AxisX : slab.AxisY;
            var first = request.Layers.First(r => r.Enabled);
            var type = doc.GetElement(request.System.Key) as AreaReinforcementType;
            if (type == null) throw new InvalidOperationException("Тип области недоступен.");
            var area = AreaReinforcement.Create(doc, floor, new XYZ(axis.X, axis.Y, 0), type.Id,
                Resolve(doc, first.Type), ElementId.InvalidElementId);
            if (area == null) throw new InvalidOperationException("Проверьте контур основания и тип области.");
            foreach (var binding in new[] { BuiltIn.REBAR_SYSTEM_TOP_MAJOR_MATCHES_TOP_MINOR,
                BuiltIn.REBAR_SYSTEM_BOTTOM_MAJOR_MATCHES_BOTTOM_MINOR, BuiltIn.REBAR_SYSTEM_TOP_MAJOR_MATCHES_BOTTOM_MAJOR,
                BuiltIn.REBAR_SYSTEM_TOP_MINOR_MATCHES_BOTTOM_MINOR })
            {
                var p = area.get_Parameter(binding);
                if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Integer && p.AsInteger() != 0)
                    p.Set(0);
            }
            // Activate requested layers before disabling defaults, including for a single minor layer.
            foreach (bool enable in new[] { true, false })
                for (int i = 0; i < 4; i++)
                {
                    var grid = request.Layers[request.MajorX ? i : i ^ 1];
                    if (grid.Enabled == enable && area.IsLayerActive(Layers[i]) != enable)
                        area.SetLayerActive(enable, Layers[i]);
                }
            for (int i = 0; i < 4; i++)
            {
                int index = request.MajorX ? i : i ^ 1;
                var grid = request.Layers[index];
                if (!grid.Enabled) continue;
                var desired = Resolve(doc, grid.Type);
                var barType = ParameterOf(area, TypeIds[i], GenericTypeIds[i]);
                var spacing = ParameterOf(area, Steps[i], GenericSteps[i]);
                if (barType == null || barType.StorageType != StorageType.ElementId ||
                    (barType.AsElementId() != desired && (barType.IsReadOnly || !barType.Set(desired))))
                    throw new InvalidOperationException(AreaLayout.Labels[index] + " — тип стержня недоступен для этой области.");
                if (spacing == null || spacing.StorageType != StorageType.Double ||
                    (Math.Abs(Mm(spacing.AsDouble()) - grid.Step) > AreaLayout.Tolerance &&
                     (spacing.IsReadOnly || !spacing.Set(UnitUtils.ConvertToInternalUnits(grid.Step, UnitTypeId.Millimeters)))))
                    throw new InvalidOperationException(AreaLayout.Labels[index] + " — проверьте правило раскладки по шагу в типе области.");
            }
            doc.Regenerate();
            return area;
        }

        private static ElementId Resolve(Document doc, BarTypeSpec specification)
        {
            var t = doc.GetElement(specification.Key) as RebarBarType;
            if (t == null || t.VersionGuid != specification.Version)
                throw new InvalidOperationException("Изменился тип арматуры. Откройте окно заново.");
            return t.Id;
        }

        private static double Mm(double feet) { return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters); }

        private static PointMm Local(SlabSnapshot slab, XYZ world)
        {
            double x = Mm(world.X) - slab.Origin.X, y = Mm(world.Y) - slab.Origin.Y;
            return new PointMm(x * slab.AxisX.X + y * slab.AxisX.Y, x * slab.AxisY.X + y * slab.AxisY.Y,
                Mm(world.Z) - slab.Origin.Z);
        }

        private static AreaLayout Read(AreaReinforcement area, Floor floor, SlabSnapshot slab,
            AreaRequest request, double[] cover)
        {
            if (area == null || area.GetHostId() != floor.Id || area.AreaReinforcementType.UniqueId != request.System.Key)
                throw new InvalidOperationException("Не подтверждён тип или основание системы.");
            for (int i = 0; i < Layers.Length; i++)
            {
                int index = request.MajorX ? i : i ^ 1;
                var grid = request.Layers[index];
                if (area.IsLayerActive(Layers[i]) != grid.Enabled)
                    throw new InvalidOperationException(AreaLayout.Labels[index] + " — Revit изменил состояние слоя.");
                if (!grid.Enabled) continue;
                var spacing = ParameterOf(area, Steps[i], GenericSteps[i]);
                if (spacing == null || Math.Abs(Mm(spacing.AsDouble()) - grid.Step) > AreaLayout.Tolerance)
                    throw new InvalidOperationException(AreaLayout.Labels[index] + " — Revit изменил шаг.");
            }
            var rods = new List<AreaLayout.Rod>();
            foreach (var id in area.GetRebarInSystemIds())
            {
                var set = floor.Document.GetElement(id) as RebarInSystem;
                if (set == null || set.SystemId != area.Id || set.GetHostId() != floor.Id)
                    throw new InvalidOperationException("Не подтверждена связь стержня с системой и плитой.");
                var type = floor.Document.GetElement(set.GetTypeId()) as RebarBarType;
                if (type == null) throw new InvalidOperationException("Нет читаемого типа стержня системы.");
                var total = set.NumberOfBarPositions;
                if (total > AreaLayout.Limit || rods.Count + total > AreaLayout.Limit)
                    throw new InvalidOperationException("Превышен лимит 25 000 отрезков.");
                for (int i = 0; i < total; i++)
                {
                    if (!set.DoesBarExistAtPosition(i)) continue;
                    var curves = set.GetTransformedCenterlineCurves(false, false, false, i);
                    try
                    {
                        if (curves.Count != 1 || !(curves[0] is Line) || !curves[0].IsBound)
                            throw new InvalidOperationException("В системе обнаружена непрямая арматура. Выберите тип без крюков и загибов.");
                        rods.Add(new AreaLayout.Rod(Local(slab, curves[0].GetEndPoint(0)),
                            Local(slab, curves[0].GetEndPoint(1)), type.UniqueId, slab.Thickness));
                    }
                    finally { foreach (var curve in curves) curve.Dispose(); }
                }
            }
            if (rods.Count == 0) throw new InvalidOperationException(
                "Revit не выдал стержни системы. Проверьте включение размещения стержней в армировании по площади в параметрах арматуры.");
            return new AreaLayout(slab, request, cover, rods);
        }
    }
}
