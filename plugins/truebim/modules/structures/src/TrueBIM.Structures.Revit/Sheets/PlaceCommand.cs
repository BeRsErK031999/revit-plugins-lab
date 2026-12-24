using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Box = TrueBIM.Structures.Revit.Sheets.SheetRules.Box;

namespace TrueBIM.Structures.Revit.Sheets
{
    [Transaction(TransactionMode.Manual)]
    public sealed class PlaceCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                var app = data.Application;
                var ui = app.ActiveUIDocument;
                if (ui == null || ui.Document.IsFamilyDocument || ui.Document.IsLinked || ui.Document.IsReadOnly)
                    throw new InvalidOperationException("Нужен доступный для изменений проект Revit.");
                if (AtomicUpdate.IsPending || ui.Document.IsModifiable)
                    throw new InvalidOperationException("Сначала завершите предыдущую операцию.");
                return new SheetPlacement(ui,app.MainWindowHandle).Run();
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
            catch (Exception ex)
            {
                Log.Error("place",ex);
                TaskDialog.Show("TrueBIM · КР · На лист",ex.Message);
                return Result.Cancelled;
            }
        }
    }

    internal sealed class SheetPlacement
    {
        private const double Mm = 1.0/304.8;
        private const double Gap = 5*Mm;
        private readonly Document doc;
        private readonly UIDocument ui;
        private readonly IntPtr owner;
        private readonly Element host;
        private readonly ViewFamilyType sectionType;
        private PlaceSettings options;
        private ViewSheet sheet;
        private PageModel page;
        private readonly Dictionary<ElementId,string> added = new Dictionary<ElementId,string>();
        private readonly List<ElementId> previous = new List<ElementId>();
        private readonly Dictionary<ElementId,int> filterChecks = new Dictionary<ElementId,int>();
        private HashSet<string> origins;

        internal SheetPlacement(UIDocument uiDoc, IntPtr window)
        {
            ui = uiDoc;
            doc = ui.Document;
            owner = window;
            var ids = ui.Selection.GetElementIds();
            if (ids.Count == 1)
            {
                var e = doc.GetElement(ids.First());
                if (e is Floor || (e is Wall && (e.Location as LocationCurve) != null &&
                    ((LocationCurve)e.Location).Curve is Line) || (e is FamilyInstance && e.Category != null &&
                    e.Category.Id.NumericValue() == (long)BuiltInCategory.OST_StructuralColumns)) host = e;
            }
            sectionType = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.Section);
        }

        internal Result Run()
        {
            var sheets = new List<IssueRow>();
            var sources = new List<IssueRow>();
            foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)))
            {
                if (v.IsTemplate) continue;
                var target = v as ViewSheet;
                if (target != null)
                {
                    if (!target.IsPlaceholder) sheets.Add(new IssueRow {
                        Id = target.Id.NumericValue(), Number = target.SheetNumber, Title = target.Name,
                        Selected = target.Id == doc.ActiveView.Id
                    });
                    continue;
                }
                var schedule = v as ViewSchedule;
                var legend = v.ViewType == ViewType.Legend;
                if (schedule != null)
                {
                    if (schedule.IsTitleblockRevisionSchedule || schedule.IsInternalKeynoteSchedule ||
                        !schedule.CanViewBeDuplicated(ViewDuplicateOption.Duplicate)) continue;
                }
                else if (!legend && (!(v is ViewPlan || v is ViewSection || v.ViewType == ViewType.DraftingView ||
                    v is View3D) || !v.CanViewBeDuplicated(ViewDuplicateOption.WithDetailing))) continue;
                sources.Add(new IssueRow {
                    Id = v.Id.NumericValue(), Title = v.Name, IsTable = schedule != null,
                    Number = schedule != null ? "Таблица" : legend ? "Легенда" : "Копия вида"
                });
            }
            if (sheets.Count == 0) throw new InvalidOperationException("Создайте лист с основной надписью в проекте.");
            var markParam = host == null ? null : host.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
            string mark = markParam == null ? "" : markParam.AsString();
            var caption = host == null ? doc.Title : doc.Title + " · " + host.Name + " · ID " + host.Id.NumericValue() +
                (string.IsNullOrWhiteSpace(mark) ? " · нет марки" : " · марка " + mark);
            var form = new PlaceWindow(caption,sheets.OrderBy(x => SheetRules.SortKey(x.Number)).ToList(),
                sources.OrderBy(x => x.IsTable).ThenBy(x => x.Title).ToList(),host != null && sectionType != null,mark);
            new WindowInteropHelper(form).Owner = owner;
            if (form.ShowDialog() != true) return Result.Cancelled;
            options = form.Request;
            sheet = doc.GetElement(HostIds.From(options.Destination)) as ViewSheet;
            if (sheet == null || !sheet.IsValidObject) throw new InvalidOperationException("Не найден лист.");
            ReadPage();

            // The committed inner transaction supplies actual regenerated Revit extents.
            // The enclosing group remains reversible until the user accepts those extents.
            using (var group = new TransactionGroup(doc,"TrueBIM · КР · Размещение на листе"))
            {
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать проверку листа.");
                try
                {
                    new SheetSession(ui).Write("TrueBIM · КР · Проверка габаритов",Build);
                    Verify();
                    var preview = new PlaceWindow(page);
                    new WindowInteropHelper(preview).Owner = owner;
                    if (preview.ShowDialog() != true) return Result.Cancelled;
                    if (group.Assimilate() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit не подтвердил размещение видов.");
                }
                finally
                {
                    if (group.GetStatus() == TransactionStatus.Started && group.RollBack() != TransactionStatus.RolledBack)
                        throw new InvalidOperationException("Откат не подтверждён. Проверьте проект.");
                }
            }
            Log.Write("place","count=" + added.Count);
            TaskDialog.Show("TrueBIM · КР · На лист","Размещено " + added.Count + " · " + sheet.SheetNumber + " " + sheet.Name);
            return Result.Succeeded;
        }

        private void ReadPage()
        {
            var existing = PlacementGuard.Existing(doc,sheet);
            origins = PlacementGuard.Known(existing);
            var bounds = sheet.Outline;
            page = new PageModel {
                Title = sheet.SheetNumber + " · " + sheet.Name,
                Page = new Box(bounds.Min.U,bounds.Min.V,bounds.Max.U,bounds.Max.V)
            };
            page.Area = new Box(page.Page.Left+20*Mm,page.Page.Bottom+options.Footer*Mm,
                page.Page.Right-10*Mm,page.Page.Top-10*Mm);
            foreach (var e in existing)
            {
                previous.Add(e.Id);
                page.Occupied.Add(Measure(e));
            }
        }

        private void Build()
        {
            if (options.Front) AddView(Section(false),"front|" + host.UniqueId);
            if (options.Across) AddView(Section(true),"across|" + host.UniqueId);
            foreach (var item in options.Sources)
            {
                var source = doc.GetElement(HostIds.From(item.Id)) as View;
                if (source == null) throw new InvalidOperationException("Не найден образец " + item.Title);
                if (item.IsTable)
                {
                    var duplicate = (ViewSchedule)doc.GetElement(source.Duplicate(ViewDuplicateOption.Duplicate));
                    Filter(duplicate);
                    var table = ScheduleSheetInstance.Create(doc,sheet.Id,duplicate.Id,Center());
                    var key = "schedule|" + source.UniqueId + "|" + options.Filter;
                    if (options.Filter == 3) key += "|" + options.Field.Length + "|" + options.Field;
                    if (options.Filter == 1 || options.Filter == 3) key += "|" + options.Value;
                    PlacementGuard.Record(table,key,origins);
                    added.Add(table.Id,duplicate.Name);
                }
                else
                {
                    var shown = source.ViewType == ViewType.Legend ? source :
                        (View)doc.GetElement(source.Duplicate(ViewDuplicateOption.WithDetailing));
                    AddView(shown,"view|" + source.UniqueId);
                }
            }
            doc.Regenerate();
            var busy = new List<Box>(page.Occupied);
            var placements = added.Keys.Select(id => new { Id = id, Size = Measure(doc.GetElement(id)) })
                .OrderByDescending(entry => entry.Size.Width*entry.Size.Height).ToList();
            foreach (var entry in placements)
            {
                var b = entry.Size;
                var destination = page.Area.Place(b.Width,b.Height,busy,Gap);
                if (destination == null)
                    throw new InvalidOperationException("Нет места для «" + added[entry.Id] + "». Выберите другой лист, масштаб или состав.");
                ElementTransformUtils.MoveElement(doc,entry.Id,new XYZ(destination.Left-b.Left,destination.Bottom-b.Bottom,0));
                busy.Add(destination);
            }
            doc.Regenerate();
        }

        private XYZ Center()
        {
            return new XYZ((page.Area.Left+page.Area.Right)*0.5,(page.Area.Bottom+page.Area.Top)*0.5,0);
        }

        private void AddView(View v, string key)
        {
            if (!Viewport.CanAddViewToSheet(doc,sheet.Id,v.Id))
                throw new InvalidOperationException("На этот лист нельзя добавить «" + v.Name + "».");
            var viewport = Viewport.Create(doc,sheet.Id,v.Id,Center());
            PlacementGuard.Record(viewport,key,origins);
            added.Add(viewport.Id,v.Name);
        }

        private void Verify()
        {
            foreach (var check in filterChecks)
            {
                var copy = doc.GetElement(check.Key) as ViewSchedule;
                if (copy == null || !copy.IsValidObject) throw new InvalidOperationException("Не найдена копия спецификации.");
                var definition = copy.Definition;
                bool applied =
#if !REVIT2022
                    options.Filter == 2 ? definition.IsFilteredBySheet :
#endif
                    definition.GetFilters().Any(f => f.FieldId.IntegerValue == check.Value &&
                        f.FilterType == ScheduleFilterType.Equal && f.IsStringValue && f.GetStringValue() == options.Value);
                if (!applied) throw new InvalidOperationException("В «" + copy.Name +
                    "» не подтвердился выбранный фильтр. Проверьте настройки шаблона.");
            }
            page.Occupied.Clear();
            foreach (var id in previous) page.Occupied.Add(Measure(doc.GetElement(id)));
            var busy = new List<Box>(page.Occupied);
            foreach (var item in added)
            {
                var box = Measure(doc.GetElement(item.Key));
                if (!page.Area.Permits(box,busy,Gap))
                    throw new InvalidOperationException("После обновления габаритов недостаточно места для «" + item.Value + "».");
                page.Added.Add(item.Value,box);
                busy.Add(box);
            }
        }

        private Box Measure(Element e)
        {
            return PlacementGuard.Measure(e,sheet);
        }

        private ViewSection Section(bool across)
        {
            var x = XYZ.BasisX;
            var wall = host as Wall;
            var inst = host as FamilyInstance;
            if (wall != null) x = ((Line)((LocationCurve)wall.Location).Curve).Direction;
            else if (inst != null) x = inst.GetTransform().BasisX;
            x = new XYZ(x.X,x.Y,0);
            if (x.GetLength() < 1e-8) throw new InvalidOperationException("Нельзя определить направление разреза.");
            x = x.Normalize();
            var y = XYZ.BasisZ;
            if (across) x = y.CrossProduct(x);
            var z = x.CrossProduct(y);
            var bb = host.get_BoundingBox(null);
            if (bb == null) throw new InvalidOperationException("Не удалось определить границы конструкции.");
            var tr = Transform.Identity;
            tr.Origin = bb.Transform.OfPoint((bb.Min+bb.Max)*0.5);
            tr.BasisX = x; tr.BasisY = y; tr.BasisZ = z;
            var local = tr.Inverse.Multiply(bb.Transform);
            var corners = new List<XYZ>();
            for (int i=0; i<8; ++i)
                corners.Add(local.OfPoint(new XYZ((i&1)==0?bb.Min.X:bb.Max.X,
                    (i&2)==0?bb.Min.Y:bb.Max.Y,(i&4)==0?bb.Min.Z:bb.Max.Z)));
            double width = corners.Max(v => Math.Abs(v.X)) + 300*Mm;
            double height = corners.Max(v => Math.Abs(v.Y)) + 300*Mm;
            double depth = corners.Max(v => Math.Abs(v.Z)) + 150*Mm;
            var box = new BoundingBoxXYZ {
                Transform = tr, Min = new XYZ(-width,-height,0), Max = new XYZ(width,height,depth)
            };
            var cut = ViewSection.CreateSection(doc,sectionType.Id,box);
            cut.Name = (across ? "Поперечный разрез " : "Продольный разрез ") + host.Id.NumericValue() + " · " + cut.Name;
            cut.Scale = options.Scale;
            if (cut.Scale != options.Scale)
                throw new InvalidOperationException("Шаблон вида не разрешил выбранный масштаб разреза.");
            return cut;
        }

        private void Filter(ViewSchedule schedule)
        {
            if (options.Filter == 0) return;
            var def = schedule.Definition;
            if (options.Filter == 2)
            {
#if REVIT2022
                throw new InvalidOperationException("В Revit 2022 недоступен отбор по видам листа. Выберите отбор по марке или тексту.");
#else
                if (!def.IsValidCategoryForFilterBySheet())
                    throw new InvalidOperationException("Для «" + schedule.Name + "» недоступен отбор по листу.");
                def.IsFilteredBySheet = true;
                filterChecks.Add(schedule.Id,-1);
                return;
#endif
            }
            var fields = def.GetFieldOrder().Select(id => def.GetField(id)).ToList();
            ScheduleField match;
            if (options.Filter == 1)
            {
                var hostMark = new ElementId(BuiltInParameter.REBAR_ELEM_HOST_MARK);
                var ownMark = new ElementId(BuiltInParameter.ALL_MODEL_MARK);
                bool hostCategory = host != null && host.Category != null && def.CategoryId == host.Category.Id;
                var parameter = hostCategory ? ownMark : hostMark;
                match = fields.FirstOrDefault(f => f.ParameterId == parameter);
                if (match == null)
                {
                    var possible = def.GetSchedulableFields().FirstOrDefault(f => f.ParameterId == parameter);
                    if (possible == null)
                        throw new InvalidOperationException("Недоступно поле марки конструкции в «" + schedule.Name + "».");
                    match = def.AddField(possible);
                    match.IsHidden = true;
                }
            }
            else
            {
                var matches = fields.Where(f => SheetRules.Names.Equals(f.ColumnHeading,options.Field) ||
                    SheetRules.Names.Equals(f.GetName(),options.Field)).ToList();
                if (matches.Count != 1)
                    throw new InvalidOperationException("В «" + schedule.Name + "» нет однозначного поля «" + options.Field + "».");
                match = matches.First();
            }
            if (!def.CanFilterByValue(match.FieldId))
                throw new InvalidOperationException("Для выбранного поля недоступен отбор по значению.");
            def.AddFilter(new ScheduleFilter(match.FieldId,ScheduleFilterType.Equal,options.Value));
            filterChecks.Add(schedule.Id,match.FieldId.IntegerValue);
        }
    }
}
