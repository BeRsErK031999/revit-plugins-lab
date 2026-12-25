using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using TrueBIM.Structures.UI.Vertical;
using TrueBIM.Structures.UI.IsoFields;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.Revit.Vertical
{
    [Transaction(TransactionMode.Manual)]
    public sealed class WallCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return VerticalCommands.Run(data.Application, false);
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class CageCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return VerticalCommands.Run(data.Application, true);
        }
    }

    internal static partial class VerticalCommands
    {
        sealed class Filter : ISelectionFilter
        {
            public bool Cage;
            public bool AllowElement(Element e) { return VerticalHost.Supports(e, Cage); }
            public bool AllowReference(Reference r, XYZ p) { return false; }
        }

        static Result Explain(string text)
        {
            TaskDialog.Show("TrueBIM · КР", text);
            return Result.Cancelled;
        }

        static double? Cover(Element e)
        {
            Parameter p = e.get_Parameter(BuiltInParameter.CLEAR_COVER_OTHER);
            if (p == null || !p.HasValue || p.StorageType != StorageType.ElementId) return null;
            var type = e.Document.GetElement(p.AsElementId()) as RebarCoverType;
            if (type == null) return null;
            return UnitUtils.ConvertFromInternalUnits(type.CoverDistance, UnitTypeId.Millimeters);
        }

        internal static Result Run(UIApplication app, bool cage, CageSet item = null, CageRegister register = null)
        {
            return RunCore(app, cage, item, register, null, null);
        }

        internal static Result RunWithField(UIApplication app, ElementId id, IsoWallField field)
        {
            return RunCore(app, false, null, null, id, field);
        }

        static Result RunCore(UIApplication app, bool cage, CageSet item, CageRegister register, ElementId fieldHost, IsoWallField field)
        {
            string operation = Guid.NewGuid().ToString("N").Substring(0, 12);
            try
            {
                UIDocument ui = app.ActiveUIDocument;
                if (ui == null || ui.Document.IsFamilyDocument || ui.Document.IsLinked)
                    return Explain("Откройте проект с несущими железобетонными конструкциями.");
                if (AtomicUpdate.IsPending) return Explain("Дождитесь завершения операции Revit.");
                Document doc = ui.Document;
                var ids = field != null ? new List<ElementId> { fieldHost } : item == null ? ui.Selection.GetElementIds().ToList() :
                    item.Hosts.Select(id => doc.GetElement(id)).Where(e => e != null).Select(e => e.Id).ToList();
                if (item != null && item.Hosts.Count != ids.Count)
                    return Explain("Один или несколько элементов ТЗА отсутствуют. Уточните состав в реестре.");
            PickHost:
                if (ids.Count == 0)
                    ids.Add(ui.Selection.PickObject(ObjectType.Element, new Filter { Cage = cage },
                        cage ? "Выберите колонну или пилон. Для группы предварительно выделите элементы." :
                               "Выберите стену. Для группы предварительно выделите элементы.").ElementId);
                if (ids.Count > 100) return Explain("Выберите не более 100 конструкций за один раз.");
                if (!cage && item == null && ids.Count > 1) return RunWalls(app, ids, operation);
                var group = new List<VerticalHost>();
                foreach (var id in ids)
                {
                    var e = doc.GetElement(id);
                    if (!VerticalHost.Supports(e, cage))
                        return Explain(cage ? "Оставьте выделенными только колонны или пилоны." : "Оставьте выделенными только стены.");
                    var h = new VerticalHost(e, cage);
                    if (group.Count > 0 && !group[0].Shape.SameAs(h.Shape))
                        return Explain("Для группы должны совпадать габариты, высота и расположение проёмов. Проверьте элемент " + id.NumericValue() + ".");
                    group.Add(h);
                }
                var first = group[0];
                var pins = new RebarWriter.PinIndex();
                var states = group.Select(h => RebarWriter.InspectVerticalInGroup(h.Element, pins)).ToArray();
                string blocked = doc.IsReadOnly ? "Проект доступен только для чтения." :
                    states.Select(s => s.BlockReason).FirstOrDefault(reason => !string.IsNullOrEmpty(reason));
                if (!doc.IsReadOnly && !string.IsNullOrEmpty(blocked))
                {
                    var decision = ReviewConflict(ui, group, states.Select(s => s.BlockReason).ToArray(), item == null && field == null);
                    if (decision == TaskDialogResult.CommandLink3 && item == null && field == null) { ids.Clear(); goto PickHost; }
                    if (decision != TaskDialogResult.CommandLink1) return Result.Cancelled;
                }
                var types = SlabReader.Types(doc);
                if (types.Count == 0) return Explain("Загрузите в проект типоразмеры арматуры.");
                var bends = new Dictionary<string, double>();
                if (cage)
                    foreach (var type in types)
                        bends.Add(type.Key, UnitUtils.ConvertFromInternalUnits(
                            ((RebarBarType)doc.GetElement(type.Key)).StirrupTieBendDiameter, UnitTypeId.Millimeters));
                var covers = group.Select(h => Cover(h.Element)).Distinct().ToList();
                var context = group.Count == 1 && !cage ? first.ReadReturns() : first.Shape;
                string draft = item == null ? "" : item.Profile;
                var pinSymbols = cage ? RebarWriter.PinSymbols(doc) : null;
            EditDraft:
                var window = new VerticalWindow(context, cage, group.Count,
                    (item == null ? first.Element.Name : item.Name) + " · ID " + first.Element.Id.NumericValue(),
                    types, bends, covers.Count == 1 ? covers[0] : null, states.Sum(s => s.OwnedCount), blocked,
                    item == null ? null : item.Name);
                new WindowInteropHelper(window).Owner = app.MainWindowHandle;
                if (cage)
                {
                    window.SetPinSymbols(pinSymbols);
                    using (var hooks = new FilteredElementCollector(doc))
                        window.SetTieHooks(hooks.OfClass(typeof(RebarHookType)).Cast<RebarHookType>()
                            .Where(h => h.Style == RebarStyle.StirrupTie)
                            .ToDictionary(h => h.UniqueId, h => h.Name + " · " +
                                (h.HookAngle * 180 / Math.PI).ToString("0.#") + "°"));
                }
                if (field != null) window.SetIsoWallField(field);
                if (!string.IsNullOrEmpty(draft)) window.ImportProfile(draft);
                if (window.ShowDialog() != true || window.Current == null)
                    return Result.Cancelled;
                string profile = item == null ? "" : window.ProfileXml();
                if (item != null && window.SaveOnly)
                {
                    RegistryCommand.Record(register, item, profile, item.Profile == profile ? item.Applied : "");
                    TaskDialog.Show("Реестр ТЗА", "Схема «" + item.Name + "» сохранена. Модель не изменена.");
                    return Result.Succeeded;
                }
                if (!string.IsNullOrEmpty(blocked)) return Result.Cancelled;
                var changes = group.Select((h, i) => new RebarWriter.VerticalChange(h, states[i], window.Current,
                    !cage && window.GroupWallRows, window.PinSymbolKey, window.TieHookKey)).ToArray();
                int added = changes.Sum(c => c.Added), removed = changes.Sum(c => c.Remove.Count),
                    kept = changes.Sum(c => c.Kept.Count);
                if (added + removed == 0)
                {
                    if (item != null) RegistryCommand.Record(register, item, profile, RegistryCommand.Describe(doc, item).Stamp);
                    TaskDialog.Show("TrueBIM · КР", "Изменений нет. Сохранено элементов арматуры — " + kept + ".");
                    return Result.Succeeded;
                }
                string shapeCheck;
                try
                {
                    foreach (var change in changes)
                        if (change.Added + change.Remove.Count != 0)
                            change.Host.CheckWallJoints(change.Individual);
                    shapeCheck = RebarWriter.CheckVerticalShapes(doc, changes);
                }
                catch (Exception failure) when (failure is InvalidOperationException || failure is ArgumentException)
                {
                    using (var issue = new TaskDialog("TrueBIM · КР · Проверка раскладки"))
                    {
                        issue.MainInstruction = "Проверьте раскладку и формы стержней";
                        issue.MainContent = failure.Message;
                        issue.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Вернуться к настройкам без потери параметров");
                        issue.CommonButtons = TaskDialogCommonButtons.Cancel;
                        if (issue.Show() != TaskDialogResult.CommandLink1) return Result.Cancelled;
                    }
                    draft = window.ProfileXml();
                    goto EditDraft;
                }
                if (window.PinSymbolKey != null)
                    shapeCheck += "\nУсловные связи KR.Pin — " + changes.Sum(c => c.Schedule.Count) +
                        " шт. Вместо стержней П-связей создаётся одна позиция на каркас. Учитывайте её в отдельной спецификации.";
                else if (changes.Any(c => c.Remove.Any(id => doc.GetElement(id) is FamilyInstance)))
                    shapeCheck += "\nУсловные позиции KR.Pin будут удалены при смене способа учёта.";
                using (var ask = new TaskDialog("TrueBIM · КР"))
                {
                    ask.MainInstruction = "Применить раскладку к выбранным конструкциям?";
                    ask.MainContent = (cage ? "" : "Позиций стержней " + window.Current.Count + ". ") +
                        string.Format("Оснований {0}. Элементов Revit создать {1}, удалить {2}, сохранить {3}.\n\n",
                        changes.Length, added, removed, kept) +
                        "Проверьте проектные параметры. Расчёт несущей способности не выполняется." +
                        (field == null ? "" : "\nИзополе служит ориентиром. Проверьте вручную зоны и обеспеченную площадь на обеих гранях.") +
                        (window.Current.Any(b => b.Group == "Main" && b.Points.Count == 3)
                            ? "\nСверьте Г-выпуски с фактической плитой, проёмами и арматурой перекрытия." : "") +
                        (window.Current.Any(b => b.Group == "JointStart" || b.Group == "JointEnd")
                            ? "\nПолки Г-узлов заходят в смежную стену. Владельцем остаётся выбранная стена." : "") +
                        (window.TieHookKey != null ? "\nКрюк с обеих сторон — " + doc.GetElement(window.TieHookKey).Name +
                            ". Сверьте положение концов и коллизии с продольными стержнями." : "") + shapeCheck +
                        (window.Current.Any(b => b.Group == "Main" && b.Points.Count == 4)
                            ? "\nСверьте смещения осей с вышележащим каркасом. Он не включён в проверку." : "") +
                        "\n\nID элементов — " + string.Join(", ", ids.Select(id => id.NumericValue().ToString()));
                    ask.CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.Cancel;
                    ask.DefaultButton = TaskDialogResult.Cancel;
                    if (ask.Show() != TaskDialogResult.Yes) return Result.Cancelled;
                }
                RebarWriter.ApplyVertical(doc, changes);
                if (item != null)
                {
                    try { RegistryCommand.Record(register, item, profile, RegistryCommand.Describe(doc, item).Stamp); }
                    catch (Exception err)
                    {
                        Log.Error(operation, err);
                        TaskDialog.Show("Реестр ТЗА", "Арматура записана. Обновить локальный реестр не удалось. " + err.Message);
                    }
                }
                Log.Write(operation, string.Format("vertical={0} hosts={1} created={2} removed={3} kept={4}",
                    cage ? "cage" : "wall", group.Count, added, removed, kept));
                TaskDialog.Show("TrueBIM · КР", string.Format("Проверено конструкций — {0}. Создано элементов арматуры — {1}, " +
                    "удалено — {2}, сохранено — {3}. Для отмены используйте один шаг Undo.", group.Count, added, removed, kept));
                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
            catch (Exception ex)
            {
                Log.Error(operation, ex);
                return Explain("Операция прервана. " + ex.Message + "\nКод операции " + operation);
            }
        }
    }
}
