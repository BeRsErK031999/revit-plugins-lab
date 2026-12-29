using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Path = System.IO.Path;

namespace TrueBIM.Structures.Revit.IsoFields
{
    internal static class CadLinks
    {
        private static readonly Guid SchemaId = new("A7045D6A-A0FA-40F0-9C08-60B1DB104FA4");

        private static Schema Storage()
        {
            var schema = Schema.Lookup(SchemaId);
            if (schema != null) return schema;
            var builder = new SchemaBuilder(SchemaId);
            builder.SetSchemaName("TrueBimKrIsoCadV1");
            builder.AddSimpleField("Manifest", typeof(string));
            builder.AddSimpleField("Source", typeof(string));
            return builder.Finish();
        }

        internal sealed class Member
        {
            public ImportInstance Link;
            public CadSet Set;
            public string Source;
        }

        internal static List<Member> Read(Document doc)
        {
            var schema = Schema.Lookup(SchemaId);
            var result = new List<Member>();
            if (schema == null) return result;
            foreach (var id in new FilteredElementCollector(doc).WherePasses(new ExtensibleStorageFilter(SchemaId)).ToElementIds())
            {
                if (doc.GetElement(id) is not ImportInstance link) continue;
                using var e = link.GetEntity(schema);
                if (e.IsValid()) result.Add(new Member { Link = link, Set = CadSet.Read(e.Get<string>("Manifest")), Source = e.Get<string>("Source") });
            }
            return result;
        }

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        private static string SourcePath(CADLinkType type)
        {
            if (!type.IsExternalFileReference()) return "";
            using var file = type.GetExternalFileReference();
            return ModelPathUtils.ConvertModelPathToUserVisiblePath(file.GetAbsolutePath());
        }

        internal static CadPoint Millimetres(XYZ p) => new(p.X * 304.8, p.Y * 304.8, p.Z * 304.8);

        // A CAD type owns its scale and reload affects ALL its instances.
        // Never take ownership of an ordinary link, a copy, or an orphan type.
        internal static List<ElementId> Apply(Document doc, CadSet set, int visible, bool displayOnly = false, int pick = -1,
            Func<string, bool> confirmRestore = null, GripCopies previewCopies = null)
        {
            var view = doc.ActiveView;
            using var copies = new GripCopies();
            if (!displayOnly) (previewCopies ?? copies).Prepare(set, doc.PathName, pick, previewCopies != null);
            var replace = new HashSet<string>();
            var managed = Read(doc);
            var own = managed.Where(m => m.Set.Id == set.Id).ToList();
            var restore = new List<string>();
            var imports = new FilteredElementCollector(doc).OfClass(typeof(ImportInstance)).Cast<ImportInstance>().ToList();
            var types = new FilteredElementCollector(doc).OfClass(typeof(CADLinkType)).Cast<CADLinkType>().ToList();
            var paths = pick < 0 ? set.Files : new[] { set.Files[pick] };
            var registration = displayOnly ? null : set.Registration();
            if (!displayOnly && !(set.Unit > 0)) throw new InvalidDataException("Выберите единицы чертежа.");
            foreach (var path in paths)
            {
                if (!Same(Path.GetExtension(path), ".dxf") && !Same(Path.GetExtension(path), ".dwg"))
                    throw new InvalidDataException("Для связи САПР нужен DXF или DWG.");
                if (!displayOnly && !File.Exists(path)) throw new FileNotFoundException("Файл недоступен. " + path);
                var members = own.Where(m => Same(m.Source, path)).ToList();
                var name = Path.GetFileName(path);
                if (members.Count > 1) throw new InvalidOperationException("Обнаружены копии связи " + name + ". Проверьте экземпляры в модели.");
                if (members.Count == 0)
                {
                    if (displayOnly) throw new InvalidOperationException("Отсутствует " + name + ". Сначала обновите комплект.");
                    if (managed.Any(m => Same(m.Source, path)) ||
                        types.Any(t => Same(t.Name, name) || Same(SourcePath(t), path)))
                        throw new InvalidOperationException(name + " уже есть в проекте. Выберите сохранённую связь или проверьте тип в «Управлении связями».");
                    continue;
                }
                var member = members.Single();
                var item = member.Link;
                var previous = member.Set.Linked(Array.IndexOf(member.Set.Files, member.Source));
                var desired = set.Linked(Array.IndexOf(set.Files, path));
                if (!item.IsLinked || doc.GetElement(item.GetTypeId()) is not CADLinkType type)
                    throw new InvalidOperationException("Изменён тип связи " + name + ". Проверьте «Управление связями».");
                if (!displayOnly && (item.Pinned || item.GroupId != ElementId.InvalidElementId ||
                                     imports.Count(x => x.GetTypeId() == type.Id) != 1))
                    throw new InvalidOperationException("Связь закреплена, скопирована или входит в группу. Проверьте " + name + ".");
                if (!displayOnly && !Same(previous, desired))
                {
                    if (!Same(SourcePath(type), previous) || types.Any(t => t.Id != type.Id && Same(SourcePath(t), desired)))
                        throw new InvalidOperationException("Проверьте путь связи или уже существующую копию " + name + ".");
                    replace.Add(path);
                }
                else if (!displayOnly && !Same(SourcePath(type), desired))
                {
                    // Revit supports LoadFrom for DWG only. Keeping the original
                    // DXF instance protects references, annotations and view overrides.
                    if (Same(Path.GetExtension(path), ".dxf"))
                        throw new InvalidOperationException("Revit изменил путь к DXF. В «Управлении связями» загрузите файл из сохранённого расположения и повторите обновление. Привязка сохранена.\n" + path);
                    if (types.Any(t => t.Id != type.Id && Same(SourcePath(t), path)))
                        throw new InvalidOperationException("Уже есть другая связь с " + name + ".");
                    restore.Add(SourcePath(type) + "\n→ " + path);
                }
            }

            if (replace.Count > 0 && previewCopies == null &&
                confirmRestore?.Invoke("Для новой геометрии Revit создаст другой экземпляр связи. Старый экземпляр и его тип будут заменены. " +
                "Проверьте настройки слоёв на видах. Исходные DXF останутся на месте.\n\n" + string.Join("\n", replace)) != true)
                throw new InvalidOperationException("Замена связи отменена.");
            if (restore.Count > 0 && confirmRestore?.Invoke(string.Join("\n\n", restore)) != true)
                throw new InvalidOperationException("Пути к файлам изменились. Обновление отменено.");

            var result = new List<ElementId>();
            using var tx = new Transaction(doc, displayOnly ? "Изополя · Видимость" : "Изополя · Связь САПР");
            tx.Start();
            foreach (var path in paths)
            {
                var link = own.SingleOrDefault(m => Same(m.Source, path))?.Link;
                if (!displayOnly)
                {
                    double unit = set.Unit * registration.Scale;
                    string target = set.Linked(Array.IndexOf(set.Files, path));
                    var states = new List<(View View, bool Hidden, OverrideGraphicSettings Graphics)>();
                    if (replace.Contains(path))
                    {
                        foreach (var other in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                                     .Where(v => !v.IsTemplate && v is ViewPlan or ViewSection or View3D && v.AreGraphicsOverridesAllowed()))
                            states.Add((other, link.IsHidden(other), other.GetElementOverrides(link.Id)));
                        RemoveOwned(doc, link);
                        link = null;
                    }
                    if (link == null)
                    {
                        using var options = new DWGImportOptions
                        {
                            Placement = ImportPlacement.Origin, Unit = ImportUnit.Millimeter, CustomScale = unit,
                            ColorMode = ImportColorMode.Preserved, ThisViewOnly = false, AutoCorrectAlmostVHLines = false
                        };
                        if (!doc.Link(target, options, view, out var id) || doc.GetElement(id) is not ImportInstance added ||
                            !added.IsLinked || added.ViewSpecific || types.Any(t => t.IsValidObject && t.Id == added.GetTypeId()))
                            throw new InvalidOperationException("Revit не создал отдельную связь «" + Path.GetFileName(path) + "».");
                        link = added;
                        if (link.Pinned) link.Pinned = false;
                        foreach (var state in states)
                        {
                            state.View.SetElementOverrides(link.Id, state.Graphics);
                            if (state.Hidden && !link.IsHidden(state.View)) state.View.HideElements(new[] { link.Id });
                        }
                    }
                    else
                    {
                        var type = (CADLinkType)doc.GetElement(link.GetTypeId());
                        using var reload = Same(SourcePath(type), target) ? type.Reload() : type.LoadFrom(target);
                        if (!LinkLoadResult.IsCodeSuccess(reload.LoadResult))
                            throw new InvalidOperationException("Не удалось обновить " + Path.GetFileName(path) + " · " + reload.LoadResult);
                    }
                    Position(doc, link, registration, unit);
                    if (!Same(SourcePath((CADLinkType)doc.GetElement(link.GetTypeId())), target))
                        throw new InvalidOperationException("Revit подключил другой файл. Проверьте путь к чертежу.");
                    using var data = new Entity(Storage());
                    data.Set("Manifest", set.Serialize());
                    data.Set("Source", path);
                    link.SetEntity(data);
                }
                result.Add(link.Id);
                bool show = visible < 0 || pick >= 0 || Same(path, set.Files[visible]);
                if (link.IsHidden(view) == show)
                {
                    if (show) view.UnhideElements(new[] { link.Id });
                    else if (link.CanBeHidden(view)) view.HideElements(new[] { link.Id });
                    else throw new InvalidOperationException("Нельзя скрыть направление на текущем виде.");
                }
                using var graphics = view.GetElementOverrides(link.Id);
                if (graphics.Transparency != set.Transparency)
                    view.SetElementOverrides(link.Id, graphics.SetSurfaceTransparency(set.Transparency));
            }
            if (tx.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit отменил изменения связей.");
            copies.Keep = true;
            return result;
        }

        private static void RemoveOwned(Document doc, ImportInstance link)
        {
            // LoadFrom is unavailable on DXF. Probe the full deletion cascade
            // in a subtransaction before touching an existing managed instance.
            var type = link.GetTypeId();
            var id = link.Id;
            using var probe = new SubTransaction(doc);
            probe.Start();
            var affected = doc.Delete(type).ToList();
            probe.RollBack();
            foreach (var key in affected)
            {
                if (key == type || key == id) continue;
                var element = doc.GetElement(key);
                if (element is GraphicsStyle or SiteLocation or ProjectLocation || element?.GetType() == typeof(Element)) continue;
                throw new InvalidOperationException("Есть зависимые элементы. Замену связи выполнить нельзя.");
            }
            doc.Delete(type);
            doc.Regenerate();
        }

        private static void Position(Document doc, ImportInstance link, CadRegistration r, double unit)
        {
            doc.Regenerate();
            var scale = doc.GetElement(link.GetTypeId()).get_Parameter(BuiltInParameter.IMPORT_SCALE);
            if (Math.Abs(scale.AsDouble() * 304.8 / unit - 1) > 1e-8)
            {
                if (scale.IsReadOnly || !scale.Set(unit / 304.8))
                    throw new InvalidOperationException("Revit не разрешил изменить масштаб.");
                doc.Regenerate();
            }
            var tr = link.GetTransform();
            if (tr.HasReflection || !tr.BasisZ.IsAlmostEqualTo(XYZ.BasisZ))
                throw new InvalidOperationException("Связь отражена или наклонена. Проверьте её положение.");
            double delta = r.Angle - Math.Atan2(tr.BasisX.Y, tr.BasisX.X);
            if (Math.Abs(delta) > 1e-10)
                ElementTransformUtils.RotateElement(doc, link.Id, Line.CreateUnbound(tr.Origin, XYZ.BasisZ), delta);
            // Origin placement can include an offset from the view's base level.
            var target = new XYZ(r.Offset.X, r.Offset.Y, r.Offset.Z) / 304.8;
            if (target.DistanceTo(tr.Origin) > 1e-9)
                ElementTransformUtils.MoveElement(doc, link.Id, target - tr.Origin);
            doc.Regenerate();
            var actual = link.GetTransform();
            if (actual.Origin.DistanceTo(target) * 304.8 > 0.01 ||
                !actual.BasisX.IsAlmostEqualTo(new XYZ(Math.Cos(r.Angle), Math.Sin(r.Angle), 0), 1e-8) ||
                Math.Abs(scale.AsDouble() * 304.8 / unit - 1) > 1e-8 || link.get_BoundingBox(null) == null)
                throw new InvalidOperationException("Не удалось подтвердить геометрию, масштаб или положение связи.");
        }
    }
}
