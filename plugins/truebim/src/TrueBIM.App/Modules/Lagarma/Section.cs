#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TrueBIM.App.Modules.Lagarma;

internal sealed class Section
{
    internal ElementId Id { get; }
    internal string Key => "Р11-" + Id.IntegerValue;
    internal int Diameter { get; private set; }
    internal int Steel { get; private set; }
    internal ElementId TypeId { get; private set; } = ElementId.InvalidElementId;
    internal ElementId SystemType { get; private set; } = ElementId.InvalidElementId;
    internal ElementId SegmentId { get; private set; } = ElementId.InvalidElementId;
    internal ElementId LevelId { get; private set; } = ElementId.InvalidElementId;
    internal ElementId? SocketId { get; private set; }
    internal XYZ A { get; private set; } = XYZ.Zero;
    internal XYZ B { get; private set; } = XYZ.Zero;
    internal double Length => A.DistanceTo(B) * 304.8;
    internal bool Reverse { get; set; }
    internal bool? OpeningAtB { get; set; }
    internal bool? RequiredOpening { get; private set; }
    internal string Advisory { get; private set; } = "";
    internal string Evidence { get; private set; } = "Направление потока неизвестно. Укажите открытый торец раструба.";
    internal bool MouthAlongCount => OpeningAtB!.Value != Reverse;
    internal XYZ Start => Reverse ? B : A;
    internal XYZ End => Reverse ? A : B;
    internal XYZ U => (End - Start).Normalize();
    internal XYZ Point(double mm) => Start + U * (mm / 304.8);
    internal string Issue { get; private set; } = "";
    internal string Original { get; private set; } = "";
    internal Mode Mode { get; set; }
    internal double Minimum { get; set; } = 150;
    internal Layout? Layout { get; private set; }
    internal readonly List<Outside> OutsidePorts = new();
    internal readonly List<(ElementId Key, StorageType Storage, object Value)> Values = new();

    private Section(ElementId id) { Id = id; }

    internal static Section Inspect(Document d, ElementId id, bool forOrder = false)
    {
        var s = new Section(id);
        try { s.Read(d, forOrder); }
        catch (Exception ex) { s.Issue = ex.Message; }
        s.Recalculate();
        return s;
    }

    internal static string Position(XYZ p) => string.Format(CultureInfo.CurrentCulture,
        "({0:0.###}, {1:0.###}, {2:0.###})", p.X * 304.8, p.Y * 304.8, p.Z * 304.8);

    private static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    private void Read(Document d, bool forOrder)
    {
        var element = d.GetElement(Id);
        if (element is RevitLinkInstance) throw new InvalidOperationException("Элемент связи. Откройте исходную модель.");
        if (!(element is Pipe p) || !(p.Location is LocationCurve loc) || !(loc.Curve is Line axis))
            throw new InvalidOperationException("Требуется прямая системная труба.");
        Require(!Schedules.IsSample(p), "Образец каталога не входит в заказ.");
        Require(!p.IsPlaceholder, "Труба-заполнитель не поддерживается.");
        A = axis.GetEndPoint(0);
        B = axis.GetEndPoint(1);
        TypeId = p.GetTypeId();
        SystemType = p.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM).AsElementId();
        LevelId = p.ReferenceLevel.Id;
        Diameter = (int)Math.Round(p.Diameter * 304.8);
        Original = Register.Stamp(p);
        Require(!d.IsReadOnly && !d.IsLinked && !d.IsFamilyDocument, "Документ недоступен для записи.");
        Require(!p.Pinned, "Труба закреплена.");
        Require(p.GroupId == ElementId.InvalidElementId, "Элемент группы.");
        Require(!d.IsWorkshared || WorksharingUtils.GetCheckoutStatus(d, Id) != CheckoutStatus.OwnedByOtherUser,
            "Труба занята другим пользователем.");
        Require(p.DesignOption == null, "Вариант конструкции. Нарезка не выполняется.");
        Require(!InsulationLiningBase.GetInsulationIds(d, Id).Any(), "Есть изоляция. Её сохранение при разбиении не гарантировано.");
        Require((Diameter == 50 || Diameter == 75 || Diameter == 110) && Math.Abs(p.Diameter * 304.8 - Diameter) < .001,
            "Диаметр отсутствует в LG_P11.");
        var segment = p.PipeSegment;
        Require(segment != null && p.PipeType.Name.IndexOf("ЛАГАРМА", StringComparison.OrdinalIgnoreCase) >= 0,
            "Выберите системный тип ЛАГАРМА.");
        SegmentId = segment!.Id;
        string metal = d.GetElement(segment.MaterialId)?.Name ?? "";
        int Kind(string text) => text.Contains("316L") ? 316 : text.Contains("304") ? 304 : 0;
        Steel = Kind(metal);
        Require(Steel != 0 && Kind(p.PipeType.Name) == Steel, "Сталь сегмента и типа не определена однозначно.");
        Require(Math.Abs(p.get_Parameter(BuiltInParameter.RBS_PIPE_OUTER_DIAMETER).AsDouble() * 304.8 - Diameter) < .001 &&
                Math.Abs(p.get_Parameter(BuiltInParameter.RBS_PIPE_INNER_DIAM_PARAM).AsDouble() * 304.8 - Diameter + 2) < .001,
            "Наружный диаметр или толщина стенки отличается от Р11.");
        var marker = p.get_Parameter(Register.Ids[Register.Created]);
        var old = p.get_Parameter(Register.Ids[Register.Audit])?.AsString();
        if (!forOrder && (marker?.AsInteger() == 1 || !string.IsNullOrEmpty(old)))
        {
            string key = p.get_Parameter(Register.Ids[Register.Run])?.AsString() ?? "";
            throw new InvalidOperationException(old == Original ? "Уже нарезано • " + key + ". Повторов нет." :
                "Участок " + key + " изменён. Автозамена отключена.\nБыло " + old + "\nСейчас " + Original);
        }
        Register.CheckCompatibility(p);
        foreach (var name in Register.Fields)
        {
            var same = p.GetParameters(name);
            Require(!same.Any(v => !v.IsShared || v.GUID != Register.Ids[name]), "Другое поле с именем «" + name + "».");
        }
        foreach (Parameter v in p.Parameters)
        {
            if (v.Definition.Name == Register.Linear || v.IsReadOnly || !v.HasValue || v.StorageType == StorageType.None) continue;
            if (v.IsShared && Register.Fields.Any(name => Register.Ids[name] == v.GUID)) continue;
            if (v.Id.IntegerValue < 0 && v.Id.IntegerValue != (int)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS) continue;
            object? value = ReadValue(v);
            if (value != null) Values.Add((v.Id, v.StorageType, value));
        }
        var directionHints = new MouthDirection();
        var notices = new List<string>();
        var ends = CutEngine.Ends(p);
        Require(ends.Length == 2 && !p.ConnectorManager.Connectors.Cast<Connector>().Any(c =>
            c.ConnectorType != ConnectorType.End && c.ConnectorType != ConnectorType.Logical),
            "Есть врезка или дополнительное подключение внутри трубы.");
        foreach (var end in ends)
        {
            bool atB = end.Origin.DistanceTo(B) < 1e-6;
            Require(atB || end.Origin.DistanceTo(A) < 1e-6, "Порт не на конце оси.");
            var refs = CutEngine.Neighbours(end);
            Require(refs.Length == (end.IsConnected ? 1 : 0), "Неоднозначное подключение торца.");
            OutsidePorts.Add(new Outside(end.Origin, refs.FirstOrDefault()));
            if (refs.Length == 1 && refs[0].Owner is FamilyInstance fi)
            {
                if (fi.Symbol.Family.Name == "ЛАГАРМА Р20 — Отвод")
                {
                    if (fi.LookupParameter("Каталожное исполнение")?.AsInteger() != 1)
                        notices.Add($"Отвод {fi.Id} вне каталога. В заказ Р20 он не входит.");
                    if (Kind(fi.Symbol.Name) != Steel)
                        notices.Add($"Проверьте сталь отвода {fi.Id}.");
                    // Keep the existing connector even for a non-catalog angle.
                    bool spigot = refs[0].CoordinateSystem.BasisZ.DotProduct(fi.GetTransform().BasisX) < -.99999;
                    directionHints.ObserveFitting(spigot == atB);
                }
                else if (fi.Symbol.Family.Name == SocketFactory.Name)
                {
                    var x = fi.GetTransform().BasisX.DotProduct((B - A).Normalize());
                    if (Math.Abs(x) > .99999) directionHints.ObserveFitting(x > 0);
                }
            }
            FlowDirectionType direction;
            try { direction = end.Direction; }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { direction = FlowDirectionType.Bidirectional; }
            if (direction == FlowDirectionType.In || direction == FlowDirectionType.Out)
                directionHints.ObserveFlow((direction == FlowDirectionType.In) == atB);
        }
        RequiredOpening = directionHints.Opening;
        Evidence = directionHints.FromFlow.HasValue ? "По потоку Revit." :
            directionHints.FromFittings.HasValue ? "По соседним фитингам." : "По высоте или настройке направления.";
        if (directionHints.Conflict)
            notices.Add("Направления у торцов расходятся. Проверьте ориентацию новых раструбов. " + Evidence);
        Advisory = string.Join(" ", notices);
        OpeningAtB = RequiredOpening;
        var symbols = new FilteredElementCollector(d).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
            .Where(x => x.Family.Name == SocketFactory.Name && x.Name == SocketFactory.TypeName(Steel)
                && x.Category.Id.IntegerValue == (int)BuiltInCategory.OST_PipeFitting).ToList();
        if (symbols.Count == 1) SocketId = symbols[0].Id;
    }

    internal static object? ReadValue(Parameter v) => v.StorageType switch
    {
        StorageType.String => v.AsString(),
        StorageType.Double => v.AsDouble(),
        StorageType.Integer => v.AsInteger(),
        StorageType.ElementId => v.AsElementId(),
        _ => null
    };

    internal string Problem { get; private set; } = "";
    internal void Recalculate()
    {
        Layout = Issue.Length == 0 ? Planner.Solve(Length, Diameter, Steel, Mode, Minimum) : null;
        Problem = Issue.Length > 0 ? Issue :
            Layout == null ? "Нет раскладки. Проверьте режим и минимальную длину." :
            Layout.Stations.Length == 0 ? "" :
            SocketId == null ? "Загрузите «" + SocketFactory.Name + "» для выбранной стали." :
            OpeningAtB == null ? "Укажите направление открытых торцов." :
            RequiredOpening != null && OpeningAtB != RequiredOpening ? "Конфликт направления. " + Evidence : "";
    }

    internal sealed class Outside
    {
        internal readonly XYZ Point;
        internal readonly ElementId? Owner;
        internal readonly ElementId? Type;
        internal readonly XYZ? Normal;
        internal readonly Transform? Transform;
        internal Outside(XYZ point, Connector? connector)
        {
            Point = point;
            Owner = connector?.Owner.Id;
            Type = connector?.Owner.GetTypeId();
            Normal = connector?.CoordinateSystem.BasisZ;
            Transform = (connector?.Owner as FamilyInstance)?.GetTransform();
        }
    }
}
#endif
