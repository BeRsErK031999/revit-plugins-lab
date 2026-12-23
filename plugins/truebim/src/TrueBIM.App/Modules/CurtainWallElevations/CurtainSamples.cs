using Autodesk.Revit.DB;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Controls = System.Windows.Controls;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.CurtainWallElevations;

// Evidence is valid only in this document and for this invocation. Never persist Reference strings.
internal sealed class CurtainSample
{
    internal const string Caption = "в свету";
    internal FamilyInstance Door { get; }
    internal Reference[] References { get; }
    internal double A { get; }
    internal double B { get; }
    internal string Signature { get; }
    internal Dimension Source { get; }
    internal static bool IsDoor(Element? e) => e is FamilyInstance && e.Category != null &&
        RevitElementIds.GetValue(e.Category.Id) == (long)BuiltInCategory.OST_Doors;
    internal static string Name(FamilyInstance door) =>
        $"{door.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString()} [{door.Id}] {door.Symbol.FamilyName} / {door.Symbol.Name}";

    internal static string Configuration(FamilyInstance door)
    {
        // Require an explicit, unambiguous angle on the instance or the symbol. No changes to the family.
        var angles = new HashSet<string>();
        var settings = new List<string> { door.Symbol.UniqueId };
        foreach (var owner in new Element[] { door, door.Symbol })
        foreach (Parameter p in owner.Parameters)
        {
            string key = p.Definition.Name;
            if (key == "Угол открывания" || key == "Угол открывания 1" || key == "Угол открывания 2")
            {
#if REVIT2022_OR_GREATER
                bool angle = p.Definition.GetDataType() == SpecTypeId.Angle;
#else
                bool angle = p.Definition.ParameterType == ParameterType.Angle;
#endif
                if (!angle || !p.HasValue || p.StorageType != StorageType.Double ||
                    Math.Abs(p.AsDouble() - Math.PI / 2) > 1e-6 || !angles.Add(key))
                    throw new InvalidOperationException("Проверьте однозначность и значение угла открывания 90°.");
            }
            if (owner == door && RevitElementIds.GetValue(p.Id) > 0 && p.HasValue)
            {
                if (p.StorageType == StorageType.Double) settings.Add(FormattableString.Invariant($"{p.Id}={p.AsDouble():F7}"));
                if (p.StorageType == StorageType.Integer) settings.Add($"{p.Id}={p.AsInteger()}");
                if (p.StorageType == StorageType.ElementId) settings.Add($"{p.Id}={p.AsElementId()}");
            }
        }
        if (!angles.SetEquals(new[] { "Угол открывания" }) &&
            !angles.SetEquals(new[] { "Угол открывания 1", "Угол открывания 2" }))
            throw new InvalidOperationException("Нет полного набора параметров угла открывания при 90°.");
        return string.Join("|", settings.OrderBy(x => x, StringComparer.Ordinal));
    }

    private CurtainSample(Dimension dim)
    {
        var doc = dim.Document;
        Source = dim;
        if (dim.NumberOfSegments != 0 || !string.IsNullOrWhiteSpace(dim.ValueOverride) ||
            dim.Curve is not Line line || !dim.Value.HasValue || dim.Value.Value <= 0 ||
            doc.GetElement(dim.OwnerViewId) is not (ViewSection or ViewPlan) || CurtainSafety.Tagged(dim))
            throw new InvalidOperationException("Нужен одиночный ручной линейный размер без замены значения.");
        References = dim.References.Cast<Reference>().ToArray();
        if (References.Length != 2 || References.Any(r => r.LinkedElementId != ElementId.InvalidElementId))
            throw new InvalidOperationException("Нужны две привязки текущего документа.");
        var owners = References.Select(r => doc.GetElement(r.ElementId)).ToList();
        var doors = owners.Where(IsDoor).Cast<FamilyInstance>().ToList();
        if (doors.Count == 0 || doors.Any(d => d.Id != doors[0].Id))
            throw new InvalidOperationException("Не определена одна дверь.");
        Door = doors[0];
        Signature = Configuration(Door);
        Transform inv = Door.GetTransform().Inverse;
        if (Math.Abs(inv.OfVector(line.Direction).X) < 0.999999)
            throw new InvalidOperationException("Размер не параллелен оси X двери.");
        var center = inv.OfPoint(dim.Origin).X * 304.8;
        A = center - dim.Value.Value * 152.4;
        B = center + dim.Value.Value * 152.4;
        foreach (var e in owners.Where(e => !IsDoor(e)))
        {
            if (e is not DetailCurve detail || detail.OwnerViewId != dim.OwnerViewId || CurtainSafety.Tagged(e) ||
                detail.GeometryCurve is not Line edge || Math.Abs(inv.OfVector(edge.Direction).X) > 1e-6)
                throw new InvalidOperationException("Не подтверждена ручная вспомогательная линия.");
            double x = inv.OfPoint(edge.GetEndPoint(0)).X * 304.8;
            if (Math.Min(Math.Abs(A-x), Math.Abs(B-x)) > CurtainAxisPlan.CheckMm)
                throw new InvalidOperationException("Линия не совпадает с границей прохода.");
        }
    }

    internal static bool Manual(Dimension d) => d.NumberOfSegments == 0 &&
        d.DimensionType.StyleType == DimensionStyleType.Linear &&
        string.Equals(d.Below?.Trim(), Caption, StringComparison.OrdinalIgnoreCase) && !CurtainSafety.Tagged(d);

    public override string ToString() =>
        $"{Source.Value * 304.8:0.##} мм · {Name(Door)} · {Source.Document.GetElement(Source.OwnerViewId).Name} · размер {Source.Id}";

    public static List<CurtainSample>? Choose(Document doc, IntPtr owner)
    {
        var available = new List<CurtainSample>();
        var issues = new List<string>();
        foreach (var d in new FilteredElementCollector(doc).OfClass(typeof(Dimension)).Cast<Dimension>())
        {
            try { if (Manual(d)) available.Add(new CurtainSample(d)); }
            catch (Exception ex) when (CurtainTransactions.Local(ex)) { issues.Add($"Размер {d.Id} — {ex.Message}"); }
        }
        var dialog = new Window { Title = "TrueBIM — Подтверждение прохода", Width = 820, Height = 470,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        new WindowInteropHelper(dialog).Owner = owner;
        var panel = new Controls.DockPanel { Margin = new Thickness(14) };
        dialog.Content = panel;
        var hint = new Controls.TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,10),
            Text = available.Count == 0 ? "Не найдены подходящие ручные размеры с подписью «в свету». Новые двери будут пропущены. Виды с прежними авторазмерами дверей останутся без изменений." :
            "Отметьте только проверенные по плану размеры «в свету» от полотна при 90° до противоположной границы. Для двух створок проверьте выбранный проход. Образец применяется к совпадающей конфигурации двери в этом запуске. Ручной размер на целевом виде сохраняется без дублирования." };
        Controls.DockPanel.SetDock(hint, Controls.Dock.Top);
        panel.Children.Add(hint);
        var actions = new Controls.StackPanel { Orientation = Controls.Orientation.Horizontal, Margin = new Thickness(0,10,0,0) };
        Controls.DockPanel.SetDock(actions, Controls.Dock.Bottom);
        panel.Children.Add(actions);
        var list = new Controls.ListBox { SelectionMode = Controls.SelectionMode.Multiple, ItemsSource = available.OrderBy(x => x.ToString()) };
        var ok = new Controls.Button { Content = "Продолжить", MinWidth = 160 };
        var cancel = new Controls.Button { Content = "Отмена", IsCancel = true, MinWidth = 90 };
        var inspect = new Controls.Button { Content = "Диагностика выбранных", MinWidth = 170 };
        inspect.Click += (_,_) => Show(list.SelectedItems.Cast<CurtainSample>().Select(x => x.Source), owner, issues);
        ok.Click += (_,_) => dialog.DialogResult = true;
        list.SelectionChanged += (_,_) => ok.Content = list.SelectedItems.Count == 0 ? "Без новых размеров дверей" : $"Подтвердить ({list.SelectedItems.Count})";
        ok.Content = "Без новых размеров дверей";
        foreach (var btn in new[] { ok, inspect, cancel }) { btn.Margin = new Thickness(0,0,8,0); actions.Children.Add(btn); }
        panel.Children.Add(list);
        return dialog.ShowDialog() == true ? list.SelectedItems.Cast<CurtainSample>().ToList() : null;
    }

    // Local read-only inspector. Its output may contain project data and never goes to the application log.
    internal static void Show(IEnumerable<Dimension> selected, IntPtr owner, IEnumerable<string>? issues = null)
    {
        var output = new StringBuilder();
        void Read(Action read)
        {
            try { read(); }
            catch (Exception ex) when (CurtainTransactions.Local(ex)) { output.AppendLine("Недоступно — " + ex.Message); }
        }
        foreach (Dimension dim in selected)
        {
            var doc = dim.Document;
            output.AppendLine($"Размер {dim.Id}, вид {dim.OwnerViewId}, тип {dim.DimensionType.Name}");
            output.AppendLine($"Число опор {dim.References.Size}, сегментов {dim.NumberOfSegments}");
#if REVIT2022_OR_GREATER
            Read(() => output.AppendLine($"Выноски включены — {dim.HasLeader}"));
#endif
            if (dim.NumberOfSegments == 0)
            {
                Read(() => output.AppendLine($"{dim.ValueString} ({dim.Value} фут.), подпись «{dim.Below}», центр {dim.Origin}"));
                Read(() => output.AppendLine($"Перенос {dim.IsTextPositionAdjustable()}, текст {dim.TextPosition}, выноска {dim.LeaderEndPosition}"));
            }
            else foreach (DimensionSegment s in dim.Segments)
            {
                Read(() => output.AppendLine($"{s.ValueString} ({s.Value} фут.), подпись «{s.Below}», центр {s.Origin}"));
                Read(() => output.AppendLine($"Перенос {s.IsTextPositionAdjustable()}, текст {s.TextPosition}, выноска {s.LeaderEndPosition}"));
            }
            var inspected = new HashSet<ElementId>();
            void Describe(Reference r)
            {
                output.Append($"Элемент {r.ElementId}, связь {r.LinkedElementId}, {r.ElementReferenceType} ");
                Read(() => output.AppendLine(r.ConvertToStableRepresentation(doc)));
                if (doc.GetElement(r.ElementId) is FamilyInstance f)
                    Read(() => output.AppendLine($"  {f.GetReferenceType(r)} «{f.GetReferenceName(r)}»"));
            }
            void Geometry(GeometryElement geo, Transform t)
            {
                foreach (GeometryObject obj in geo)
                {
                    if (obj is GeometryInstance nested)
                    {
                        var world = t.Multiply(nested.Transform);
                        output.AppendLine($"Вложенная геометрия {world.Origin}, X {world.BasisX}, Y {world.BasisY}, Z {world.BasisZ}");
                        Geometry(nested.GetSymbolGeometry(), world);
                    }
                    if (obj is Solid solid)
                        foreach (var face in solid.Faces.OfType<PlanarFace>())
                        {
                            output.AppendLine($"Грань {t.OfPoint(face.Origin)}, нормаль {t.OfVector(face.FaceNormal)}");
                            if (face.Reference != null) Read(() => Describe(face.Reference));
                        }
                }
            }
            foreach (Reference r in dim.References)
            {
                Read(() => Describe(r));
                if (r.LinkedElementId != ElementId.InvalidElementId) { output.AppendLine("Связанный файл пропущен."); continue; }
                if (doc.GetElement(r.ElementId) is DetailCurve line)
                    Read(() => output.AppendLine($"Линия {line.GeometryCurve.GetEndPoint(0)} — {line.GeometryCurve.GetEndPoint(1)}"));
                if (doc.GetElement(r.ElementId) is not FamilyInstance f || !inspected.Add(f.Id)) continue;
                var tr = f.GetTransform();
                output.AppendLine($"{Name(f)} · {f.UniqueId} · тип {f.Symbol.UniqueId} · семейство {f.Symbol.Family.UniqueId}");
#if REVIT2022_OR_GREATER
                output.AppendLine($"Версия семейства {f.Symbol.Family.VersionGuid}, типа {f.Symbol.VersionGuid}");
#endif
                output.AppendLine($"{f.Category?.Name} · основа {f.Host?.Id} · вложенные {string.Join(", ", f.GetSubComponentIds())}");
                output.AppendLine($"Начало {tr.Origin} · X {tr.BasisX} · Y {tr.BasisY} · Z {tr.BasisZ} · зеркало {f.Mirrored}, сторона {f.FacingFlipped}, рука {f.HandFlipped}");
                foreach (var e in new Element[] { f, f.Symbol })
                foreach (Parameter p in e.Parameters) Read(() =>
                {
#if REVIT2022_OR_GREATER
                    string spec = p.Definition.GetDataType().TypeId;
#else
                    string spec = p.Definition.ParameterType.ToString();
#endif
                    string val = p.StorageType switch
                    {
                        StorageType.Double => p.AsDouble().ToString("R"), StorageType.Integer => p.AsInteger().ToString(),
                        StorageType.ElementId => p.AsElementId().ToString(), _ => p.AsString() ?? ""
                    };
                    output.AppendLine($"{e.Id} · {p.Definition.Name} {(p.IsShared ? p.GUID.ToString() : "")} · {spec} · {p.StorageType} · API {val} · {p.AsValueString()}");
                });
                foreach (FamilyInstanceReferenceType kind in Enum.GetValues(typeof(FamilyInstanceReferenceType)))
                    if (kind != FamilyInstanceReferenceType.NotAReference) Read(() =>
                    {
                        var refs = f.GetReferences(kind);
                        if (refs != null) foreach (var rf in refs) Read(() => Describe(rf));
                    });
                Read(() =>
                {
                    var v = (View)doc.GetElement(dim.OwnerViewId);
                    output.AppendLine($"Скрыт на виде {f.IsHidden(v)}. Видимые плоские грани в координатах проекта (футы)");
                    var geo = f.get_Geometry(new Options { View = v, ComputeReferences = true });
                    if (geo != null) Geometry(geo, Transform.Identity);
                });
            }
            if (dim.NumberOfSegments == 0) Read(() =>
            {
                var sample = new CurtainSample(dim);
                output.AppendLine($"Угол 90°. Границы по локальной X, мм {sample.A:F2} … {sample.B:F2}. Сверьте обе с планом.");
            });
        }
        if (issues != null) foreach (string issue in issues) output.AppendLine(issue);
        var dialog = new Window { Title = "TrueBIM — Диагностика привязок · только чтение", Width = 900, Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = new Controls.TextBox
            {
                IsReadOnly = true, Text = output.Length == 0 ? "Выберите образец для диагностики." : output.ToString(),
                VerticalScrollBarVisibility = Controls.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Controls.ScrollBarVisibility.Auto
            }};
        new WindowInteropHelper(dialog).Owner = owner;
        dialog.ShowDialog();
    }
}
