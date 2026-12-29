using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace TrueBIM.Structures.Revit.IsoFields
{
    internal static class CadWorkflow
    {
        private const string Title = "Изополя ЛИРА · Связь САПР";

        internal static Result Show(UIApplication app)
        {
            var ui = app.ActiveUIDocument;
            var doc = ui.Document;
            var view = doc.ActiveView;
            if (doc.IsReadOnly || doc.IsModifiable || view is View3D { IsPerspective: true } ||
                view is not (View3D or ViewPlan or ViewSection) || !view.AreGraphicsOverridesAllowed())
            {
                TaskDialog.Show(Title, "Откройте редактируемый проект на плане, разрезе или ортогональном 3D-виде.");
                return Result.Cancelled;
            }
            var selection = ui.Selection.GetElementIds();
            var members = CadLinks.Read(doc);
            var sets = new List<CadSet>();
            var directions = new Dictionary<Guid, int>();
            foreach (var group in members.GroupBy(m => m.Set.Id))
            {
                var set = group.First().Set;
                var visible = group.Where(m => !m.Link.IsHidden(view)).ToArray();
                directions.Add(set.Id, visible.Length == 1 ? Array.IndexOf(set.Files, visible[0].Source) : -1);
                set.Transparency = Math.Max(0, view.GetElementOverrides((visible.FirstOrDefault() ?? group.First()).Link.Id).Transparency);
                sets.Add(set);
            }
            var selected = members.FirstOrDefault(m => selection.Contains(m.Link.Id))?.Set.Id;
            if (selected == null && sets.Count == 1) selected = sets[0].Id;
            var hint = view.Name + "   ·   " + (selection.Count == 0 ? "Координаты от внутреннего начала Revit" :
                "Выбрано элементов — " + selection.Count + ". Укажите соответствующие точки на модели.");
            var window = new CadWindow(hint, sets, directions, selected);
            new WindowInteropHelper(window).Owner = app.MainWindowHandle;
            while (true)
            {
                window.ResetAction();
                window.ShowDialog();
                if (window.Action == CadAction.Cancel) return Result.Cancelled;
                try
                {
                    if (window.Action == CadAction.Grips)
                    {
                        var set = window.Current;
                        int file = Math.Max(0, window.VisibleMap);
                        var drawing = GripDrawing.Open(set.Files[file], set.Unit);
                        var hosts = GripModel.Read(doc, selection, set.Registration());
                        var editor = new GripWindow(set, file, hosts, drawing);
                        new WindowInteropHelper(editor).Owner = app.MainWindowHandle;
                        if (editor.ShowDialog() == true) window.RefreshGrips();
                    }
                    else if (window.Action == CadAction.Pick && window.PointIndex % 2 == 1)
                    {
                        var hit = Pick(ui, null, window.Snap, window.PointIndex);
                        window.SetPoint(CadLinks.Millimetres(hit));
                    }
                    else if (window.Action is CadAction.Preview or CadAction.Pick)
                        Preview(ui, window);
                    else
                    {
                        var set = window.Current;
                        bool display = window.Action == CadAction.Display;
                        var ids = CadLinks.Apply(doc, set, window.VisibleMap, display, confirmRestore: ConfirmRestore);
                        window.Close();
                        if (!display) TaskDialog.Show(Title, $"Связей в модели — {ids.Count}. Привязка сохранена в проекте.\n" +
                            set.Summary(set.Registration()) + "\n\n" + Extents(doc, ids) +
                            "\nВидимость зависит от диапазона вида, подрезки и настроек импортированных категорий.");
                        return Result.Succeeded;
                    }
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException) { }
                catch (Exception ex) { window.Error(ex.Message); }
            }
        }

        private static bool ConfirmRestore(string paths)
        {
            using var dialog = new TaskDialog(Title)
            {
                MainInstruction = "Подтвердите замену связи САПР",
                MainContent = paths,
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.Cancel,
                DefaultButton = TaskDialogResult.Cancel
            };
            return dialog.Show() == TaskDialogResult.Yes;
        }

        private static string Extents(Document doc, ICollection<ElementId> ids)
        {
            var boxes = ids.Select(id => doc.GetElement(id).get_BoundingBox(null)).Where(b => b != null).ToList();
            if (boxes.Count == 0) return "Нет видимой геометрии.";
            var size = new XYZ(boxes.Max(b => b.Max.X) - boxes.Min(b => b.Min.X),
                boxes.Max(b => b.Max.Y) - boxes.Min(b => b.Min.Y), boxes.Max(b => b.Max.Z) - boxes.Min(b => b.Min.Z)) * 304.8;
            return $"Габариты вдоль осей модели с учётом подписей, мм\n{size.X:0.#} × {size.Y:0.#} × {size.Z:0.#}";
        }

        private static void Preview(UIDocument ui, CadWindow window)
        {
            var doc = ui.Document;
            var current = window.Current;
            bool pick = window.Action == CadAction.Pick;
            int map = pick ? Math.Max(0, window.VisibleMap) : -1;
            var set = CadSet.Read(current.Serialize());
            if (pick)
            {
                // Pick in the source coordinate system, independent of partially entered pairs.
                set.ByPoints = false;
                set.Turn = set.Dz = 0;
                set.Factor = 1;
                set.Transparency = 0;
            }
            using var temp = new GripCopies();
            using var group = new TransactionGroup(doc, "Изополя · Предпросмотр");
            group.Start();
            var viewport = ui.GetOpenUIViews().FirstOrDefault(v => v.ViewId == doc.ActiveView.Id);
            var zoom = viewport?.GetZoomCorners();
            try
            {
                var ids = CadLinks.Apply(doc, set, window.VisibleMap, pick: map, confirmRestore: ConfirmRestore, previewCopies: temp);
                ui.RefreshActiveView();
                if (viewport != null && doc.GetElement(ids[pick ? 0 : Math.Max(0, window.VisibleMap)]).get_BoundingBox(null) is BoundingBoxXYZ box)
                {
                    // Project all eight corners. Min and Max alone may coincide in an isometric view.
                    var v = doc.ActiveView;
                    var size = box.Max - box.Min;
                    double Span(XYZ axis) => Math.Abs(axis.X * size.X) + Math.Abs(axis.Y * size.Y) + Math.Abs(axis.Z * size.Z);
                    var center = (box.Min + box.Max) / 2;
                    var diagonal = (v.RightDirection * Math.Max(1, Span(v.RightDirection)) +
                        v.UpDirection * Math.Max(1, Span(v.UpDirection))) * 0.54;
                    viewport.ZoomAndCenterRectangle(center - diagonal, center + diagonal);
                }
                if (pick) window.SetPoint(CadLinks.Millimetres(Pick(ui, ids[0], window.Snap, window.PointIndex)));
                else
                {
                    using var info = new TaskDialog(Title)
                    {
                        MainInstruction = "Проверьте положение связей на виде",
                        MainContent = Extents(doc, ids) + "\n" + set.Summary(set.Registration()) +
                            "\n\nДля осмотра используйте колесо мыши. Esc завершит осмотр без записи.",
                        CommonButtons = TaskDialogCommonButtons.Close
                    };
                    info.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Осмотреть на виде");
                    if (info.Show() == TaskDialogResult.CommandLink1)
                        ui.Selection.PickObject(ObjectType.PointOnElement, "Проверьте совмещение. Нажмите Esc или выберите точку для возврата.");
                }
            }
            finally
            {
                group.RollBack();
                if (zoom?.Count == 2) viewport.ZoomAndCenterRectangle(zoom[0], zoom[1]);
                ui.RefreshActiveView();
            }
        }

        private sealed class Filter : ISelectionFilter
        {
            internal ElementId Source;
            public bool AllowElement(Element e) => Source != null ? e.Id == Source : e is not (ImportInstance or RevitLinkInstance);
            public bool AllowReference(Reference r, XYZ p) => Source == null || r.ElementId == Source;
        }

        private static XYZ Pick(UIDocument ui, ElementId source, bool snap, int index)
        {
            var reference = ui.Selection.PickObject(ObjectType.PointOnElement, new Filter { Source = source },
                "Укажите точку " + "ABC"[index / 2] + (source == null ? " на конструкции Revit" : " на чертеже САПР") +
                (snap ? " у нужной вершины" : "") + ". Esc — вернуться.");
            var point = reference.GlobalPoint ?? throw new InvalidOperationException("Revit не определил координаты. Повторите на 3D-виде.");
            if (!snap) return point;
            var element = ui.Document.GetElement(reference);
            if (source != null) return Nearest(element.get_Geometry(new Options()), point);
            var geometry = element.GetGeometryObjectFromReference(reference);
            if (element is FamilyInstance family)
            {
                var transform = family.GetTransform();
                return transform.OfPoint(Nearest(geometry, transform.Inverse.OfPoint(point)));
            }
            return Nearest(geometry, point);
        }

        internal static XYZ Nearest(GeometryObject geometry, XYZ point)
        {
            XYZ best = null;
            double distance = double.MaxValue;
            void Test(XYZ p)
            {
                double d = p.DistanceTo(point);
                if (d < distance) { best = p; distance = d; }
            }
            void Visit(GeometryObject item)
            {
                switch (item)
                {
                    case GeometryElement elements: foreach (var child in elements) Visit(child); break;
                    case GeometryInstance instance: Visit(instance.GetInstanceGeometry()); break;
                    case Solid solid: foreach (Edge edge in solid.Edges) Visit(edge); break;
                    case Face face: foreach (EdgeArray loop in face.EdgeLoops) foreach (Edge edge in loop) Visit(edge); break;
                    case Edge edge: Visit(edge.AsCurve()); break;
                    case Curve c when c.IsBound: Test(c.GetEndPoint(0)); Test(c.GetEndPoint(1)); break;
                    case PolyLine line: foreach (var p in line.GetCoordinates()) Test(p); break;
                    case Mesh mesh: foreach (var p in mesh.Vertices) Test(p); break;
                    case Point vertex: Test(vertex.Coord); break;
                }
            }
            Visit(geometry);
            return best ?? throw new InvalidOperationException("Вершина не найдена. Снимите «К вершине» или введите координаты.");
        }
    }
}
