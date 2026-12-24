using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using TrueBIM.Structures.Slabs.Vertical;
using TrueBIM.Structures.UI.Vertical;

namespace TrueBIM.Structures.Revit.Vertical
{
    [Transaction(TransactionMode.Manual)]
    public sealed class RegistryCommand : IExternalCommand
    {
        sealed class CageFilter : ISelectionFilter
        {
            public bool AllowElement(Element element) { return VerticalHost.Supports(element, true); }
            public bool AllowReference(Reference r, XYZ p) { return false; }
        }

        public Result Execute(ExternalCommandData command, ref string message, ElementSet elements)
        {
            try
            {
                UIApplication app = command.Application;
                UIDocument ui = app.ActiveUIDocument;
                if (ui == null || ui.Document.IsFamilyDocument || ui.Document.IsLinked || AtomicUpdate.IsPending)
                    throw new InvalidOperationException("Откройте проект и завершите предыдущую операцию.");
                Document doc = ui.Document;
                string model = doc.IsWorkshared && doc.WorksharingCentralGUID != Guid.Empty ?
                    doc.WorksharingCentralGUID.ToString("D") : doc.PathName.ToUpperInvariant();
                if (string.IsNullOrEmpty(model)) throw new InvalidOperationException("Сохраните проект перед созданием реестра ТЗА.");
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "KR.Rebar", "Cages");
                var register = new CageRegister(root, doc.ProjectInformation.UniqueId + "|" + model);
                Guid focus = Guid.Empty;
                while (true)
                {
                    var pins = new RebarWriter.PinIndex();
                    var rows = register.Read().Select(s => DescribeWithPins(doc, s, pins)).ToList();
                    var window = new CageRegisterWindow(doc.Title, rows, focus, ui.Selection.GetElementIds().Count);
                    new WindowInteropHelper(window).Owner = app.MainWindowHandle;
                    if (window.ShowDialog() != true) return Result.Succeeded;
                    var item = window.Selected;
                    try
                    {
                        switch (window.Action)
                        {
                            case CageAction.Create:
                            case CageAction.Change:
                                bool create = window.Action == CageAction.Create;
                                if (create) item = null;
                                var hosts = Members(ui, create);
                                focus = create ? Guid.NewGuid() : item.Id;
                                register.Change(item, new CageSet(focus, create ? window.GroupName : item.Name, hosts,
                                    create ? "" : item.Profile, ""));
                                break;
                            case CageAction.Rename:
                                register.Change(item, new CageSet(item.Id, window.GroupName, item.Hosts, item.Profile, item.Applied));
                                focus = item.Id;
                                break;
                            case CageAction.Remove:
                                register.Change(item, null);
                                focus = Guid.Empty;
                                break;
                            case CageAction.Pick:
                                var ids = item.Hosts.Select(id => doc.GetElement(id)).Where(e => e != null).Select(e => e.Id).ToList();
                                if (ids.Count == 0) throw new InvalidOperationException("Ни один элемент группы не найден.");
                                ui.Selection.SetElementIds(ids);
                                return Result.Succeeded;
                            case CageAction.Edit:
                                return VerticalCommands.Run(app, true, item, register);
                        }
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException) { }
                    catch (InvalidDataException ex) { TaskDialog.Show("Реестр ТЗА", ex.Message); }
                    catch (InvalidOperationException ex) { TaskDialog.Show("Реестр ТЗА", ex.Message); }
                    catch (ArgumentException ex) { TaskDialog.Show("Реестр ТЗА", ex.Message); }
                }
            }
            catch (Exception ex)
            {
                Log.Error("registry", ex);
                TaskDialog.Show("Реестр ТЗА", ex.Message);
                return Result.Cancelled;
            }
        }

        static string[] Members(UIDocument ui, bool preselection)
        {
            var ids = preselection ? ui.Selection.GetElementIds().ToList() : new List<ElementId>();
            if (ids.Count == 0)
                ids = ui.Selection.PickObjects(ObjectType.Element, new CageFilter(),
                    "Выберите весь состав ТЗА и нажмите «Готово».").Select(r => r.ElementId).ToList();
            if (ids.Count < 1 || ids.Count > 100)
                throw new InvalidOperationException("Выберите от 1 до 100 колонн или пилонов.");
            VerticalSection section = null;
            var keys = new List<string>();
            foreach (var id in ids)
            {
                var h = new VerticalHost(ui.Document.GetElement(id), true);
                if (h.Shape.Openings.Count != 0 || (section != null && !section.SameAs(h.Shape)))
                    throw new InvalidOperationException("Выберите прямоугольные конструкции одинаковых размеров без проёмов.");
                // Use the same reference section as the editor. Adjacent
                // comparisons alone can accumulate tolerance across the group.
                if (section == null) section = h.Shape;
                keys.Add(h.Element.UniqueId);
            }
            return keys.ToArray();
        }

        // Fast display status only. The editor always performs full ownership and
        // geometry validation before offering to change any physical element.
        internal static CageRow Describe(Document doc, CageSet item)
        {
            return DescribeWithPins(doc, item, new RebarWriter.PinIndex());
        }

        static CageRow DescribeWithPins(Document doc, CageSet item, RebarWriter.PinIndex pins)
        {
            var ids = new List<string>();
            var versions = new List<string>();
            int reinforced = 0;
            bool unavailable = false;
            foreach (string key in item.Hosts)
            {
                Element e = doc.GetElement(key);
                if (e == null || !VerticalHost.Supports(e, true) || !RebarHostData.IsValidHost(e))
                {
                    ids.Add("—");
                    unavailable = true;
                    continue;
                }
                ids.Add(e.Id.NumericValue().ToString());
                versions.Add(e.UniqueId + ":" + e.VersionGuid);
                if (!RebarWriter.AppendPinStamp(e, versions, pins)) unavailable = true;
                using (var data = RebarHostData.GetRebarHostData(e))
                {
                    if (data == null) { unavailable = true; continue; }
                    var bars = data.GetRebarsInHost();
                    if (bars.Count > 0) reinforced++;
                    foreach (var bar in bars) versions.Add(bar.UniqueId + ":" + bar.VersionGuid);
                    if (data.GetAreaReinforcementsInHost().Count > 0 || data.GetPathReinforcementsInHost().Count > 0 ||
                        data.GetRebarContainersInHost().Count > 0 || data.GetFabricAreasInHost().Count > 0 ||
                        data.GetFabricSheetsInHost().Count > 0) unavailable = true;
                }
            }
            string stamp = unavailable ? "" : CageRegister.Fingerprint(versions);
            return new CageRow
            {
                Set = item, Members = string.Join(", ", ids), Stamp = stamp,
                Status = unavailable ? "Проверьте состав" : reinforced == 0 ? "Без стержней" :
                    reinforced != item.Hosts.Count ? "Армировано частично" :
                    item.Applied == stamp ? "Применено" : "Требует сверки"
            };
        }

        internal static void Record(CageRegister register, CageSet item, string profile, string stamp)
        {
            register.Change(item, new CageSet(item.Id, item.Name, item.Hosts, profile, stamp));
        }
    }
}
