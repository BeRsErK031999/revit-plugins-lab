#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using System;
using System.IO;
using System.Linq;
using RvtApp = Autodesk.Revit.ApplicationServices.Application;

namespace TrueBIM.App.Modules.Lagarma;

internal static class SocketFactory
{
    internal const string Name = "ЛАГАРМА — Раструб Р11";
    internal const string Diameter = "Номинальный диаметр";
    internal const string Axis = "Основание раструба";
    internal const string Open = "Открытый торец";
    internal const string BasePort = "Р11 · подвод";
    internal const string MouthPort = "Р11 · вход гладкого конца";
    internal static string TypeName(int steel) => steel == 316 ? "AISI 316L • 03Х17Н14М3" : "AISI 304 • 08Х18Н10";
    internal static string Metal(int steel) => steel == 316 ? "03Х17Н14М3 (AISI 316L)" : "08Х18Н10 (AISI 304)";
    internal static double Ft(double mm) => mm / 304.8;
    private static readonly XYZ X = XYZ.BasisX, Y = XYZ.BasisY, Z = XYZ.BasisZ;
    private const double Neck = 4.2;

    internal static void Export(string resource, string path)
    {
        using var source = typeof(SocketFactory).Assembly.GetManifestResourceStream("Lagarma." + resource)
            ?? throw new InvalidDataException("Нет ресурса " + resource);
        using var output = File.Create(path);
        source.CopyTo(output);
    }

    internal static void Create(RvtApp app, string path, string template)
    {
        if (File.Exists(path)) throw new IOException("Семейство уже существует. Выберите другую папку.");
        string tmp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        string original = app.SharedParametersFilename;
        string shared = Path.Combine(tmp, "Shared.txt");
        string table = Path.Combine(tmp, "LG_P11.csv");
        try
        {
            Export("Shared.txt", shared);
            Export("LG_P11.csv", table);
            var doc = app.NewFamilyDocument(template);
            try
            {
                app.SharedParametersFilename = shared;
                var group = app.OpenSharedParameterFile().Groups.get_Item("ЛАГАРМА");
                using var tx = new Transaction(doc, Name);
                tx.Start();
                Make(doc, group, table);
                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Не удалось создать раструб.");
                doc.SaveAs(path, new SaveAsOptions { Compact = true });
            }
            finally { doc.Close(false); }
        }
        finally
        {
            app.SharedParametersFilename = original;
            File.Delete(table);
            File.Delete(shared);
            Directory.Delete(tmp);
        }
    }

    private static void Make(Document doc, DefinitionGroup group, string table)
    {
        var family = doc.OwnerFamily;
        family.FamilyCategory = Category.GetCategory(doc, BuiltInCategory.OST_PipeFitting);
        family.get_Parameter(BuiltInParameter.FAMILY_ALWAYS_VERTICAL).Set(0);
        family.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE).Set((int)PartType.Union);
        if (FamilySizeTableManager.GetFamilySizeTableManager(doc, family.Id) == null)
            FamilySizeTableManager.CreateFamilySizeTableManager(doc, family.Id);
        var manager = FamilySizeTableManager.GetFamilySizeTableManager(doc, family.Id);
        var error = new FamilySizeTableErrorInfo();
        if (!manager.ImportSizeTable(doc, table, error))
            throw new InvalidOperationException("LG_P11 " + error.FamilySizeTableErrorType);
        var m = doc.FamilyManager;
        m.NewType(TypeName(316));
        var geo = BuiltInParameterGroup.PG_GEOMETRY;
        var id = BuiltInParameterGroup.PG_IDENTITY_DATA;
        var diam = m.AddParameter(Diameter, geo, ParameterType.PipeSize, true);
        m.Set(diam, Ft(75));
        m.SetDescription(diam, "Наружный диаметр системной трубы в мм. Допустимы 50, 75 и 110.");
        var steel = m.AddParameter("Сталь корпуса", BuiltInParameterGroup.PG_MATERIALS, ParameterType.Material, false);
        FamilyParameter Add(string key, bool instance, BuiltInParameterGroup section, string? expression = null)
        {
            FamilyParameter p;
            try { p = m.AddParameter((ExternalDefinition)group.Definitions.get_Item(key), section, instance); }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException ex)
            {
                throw new InvalidOperationException("Не создан общий параметр «" + key + "». " + ex.Message, ex);
            }
            if (expression != null) m.SetFormula(p, expression);
            return p;
        }
        var alloy = Add("Материал", false, id);
        Add("Наименование", false, id, "\"Раструб Р11 в составе трубы\"");
        Add("Толщина стенки", false, geo, "1 мм");
        Add("Размер D", true, geo, Diameter);
        string Lookup(string col) => $"size_lookup(\"LG_P11\", \"{col}\", 0 мм, {Diameter})";
        Add("Диаметр раструба D1", true, geo, Lookup("OD"));
        Add("Внутренний диаметр d1", true, geo, Lookup("ID"));
        Add("Длина раструба", true, geo, Lookup("H"));
        Add("Глубина соединения мин", true, geo, Lookup("INS_MIN"));
        Add("Глубина соединения макс", true, geo, Lookup("INS_MAX"));
        Add("Материал уплотнения", true, id, "\"EPDM\"");
        foreach (int kind in new[] { 316, 304 })
        {
            if (kind == 304) m.NewType(TypeName(kind));
            m.Set(alloy, Metal(kind));
            string name = "ЛАГАРМА • " + Metal(kind) + (kind == 316 ? " • 7980 кг на м³" : " • 7900 кг на м³");
            var materialId = MakeMaterial(doc, name, kind == 316 ? new Color(174, 188, 195) : new Color(191, 190, 185));
            var properties = new StructuralAsset("ЛАГАРМА • физические свойства " + (kind == 316 ? "316L" : "304"), StructuralAssetClass.Metal);
            properties.Density = UnitUtils.ConvertToInternalUnits(kind == 316 ? 7980 : 7900, UnitTypeId.KilogramsPerCubicMeter);
            ((Material)doc.GetElement(materialId)).StructuralAssetId = PropertySetElement.Create(doc, properties).Id;
            m.Set(steel, materialId);
        }
        m.CurrentType = m.Types.Cast<FamilyType>().First(t => t.Name == TypeName(316));
        ElementId seal = MakeMaterial(doc, "ЛАГАРМА • уплотнение", new Color(39, 42, 45));
        foreach (var size in new[] { (50, 61, 51, 42), (75, 87, 76, 50), (110, 123, 111, 57) })
        {
            var (d, od, inner, length) = size;
            double r = d / 2.0, outer = od / 2.0, n = inner / 2.0, t = length;
            var show = m.AddParameter("Показать Ø" + d, BuiltInParameterGroup.INVALID, ParameterType.YesNo, true);
            m.SetFormula(show, Diameter + " = " + d + " мм");
            // The profile is taken from the long P11, without its straight pipe or label.
            var body = Revolve(doc, -Neck, r, -0.4, n + 1, t - 16, n + 1, t - 14.5, outer - 1, t - 13.2, outer,
                t - 6.2, outer, t - 4.9, outer - 1, t - 3.4, n + 1, t, n + 1, t, n, t - 4.2, n, t - 5.8, outer - 1.6,
                t - 6.8, outer - 1, t - 12.6, outer - 1, t - 13.6, outer - 1.6, t - 15.2, n, 0, n, -Neck, r - 1);
            var ring = Revolve(doc, t - 13.3, n + 1, t - 12.2, outer - 1, t - 7.2, outer - 1, t - 6.1, n + 1,
                t - 6.1, n, t - 7.4, r + .05, t - 9, r + 1, t - 10.4, r + .05, t - 12.2, r + .05, t - 13.3, n);
            m.AssociateElementParameterToFamilyParameter(body.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM), steel);
            ring.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM).Set(seal);
            foreach (var piece in new[] { body, ring })
                m.AssociateElementParameterToFamilyParameter(piece.get_Parameter(BuiltInParameter.IS_VISIBLE_PARAM), show);
        }

        var plane = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .First(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);
        var basePlane = new FilteredElementCollector(doc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>()
            .First(p => Math.Abs(p.Normal.X) > .9999 && Math.Abs(p.GetPlane().Origin.X) < 1e-6);
        basePlane.Name = Axis;
        var side = doc.FamilyCreate.NewReferencePlane(X * Ft(50) - Y * Ft(105), X * Ft(50) + Y * Ft(105), Z, plane);
        side.Name = Open;
        var refs = new ReferenceArray();
        refs.Append(basePlane.GetReference());
        refs.Append(side.GetReference());
        doc.Regenerate();
        var dim = doc.FamilyCreate.NewLinearDimension(plane, Line.CreateBound(Y * Ft(92), X * Ft(50) + Y * Ft(92)), refs);
        dim.FamilyLabel = m.get_Parameter("Длина раструба");
        var first = Port(doc, -X, Neck, diam, BasePort);
        var second = Port(doc, X, 0, diam, MouthPort);
        first.SetLinkedConnectorElement(second);
        doc.Regenerate();
    }

    private static ElementId MakeMaterial(Document doc, string name, Color color)
    {
        var id = Material.Create(doc, name);
        var material = (Material)doc.GetElement(id);
        material.Color = color;
        material.Shininess = 80;
        material.Smoothness = 75;
        return id;
    }

    private static FreeFormElement Revolve(Document doc, params double[] profile)
    {
        var loop = new CurveLoop();
        XYZ Point(int i) => X * Ft(profile[i]) + Z * Ft(profile[i + 1]);
        for (int i = 0; i < profile.Length; i += 2)
            loop.Append(Line.CreateBound(Point(i), Point((i + 2) % profile.Length)));
        return FreeFormElement.Create(doc, GeometryCreationUtilities.CreateRevolvedGeometry(
            new Frame(XYZ.Zero, Z, -Y, X), new[] { loop }, 0, Math.PI * 2));
    }

    private static ConnectorElement Port(Document doc, XYZ axis, double distance, FamilyParameter diameter, string label)
    {
        var circle = new CurveArray();
        circle.Append(Arc.Create(XYZ.Zero, Ft(3), 0, Math.PI, Y, Z));
        circle.Append(Arc.Create(XYZ.Zero, Ft(3), Math.PI, 2 * Math.PI, Y, Z));
        var loops = new CurveArrArray();
        loops.Append(circle);
        var sk = SketchPlane.Create(doc, Plane.CreateByNormalAndOrigin(axis, XYZ.Zero));
        var host = doc.FamilyCreate.NewExtrusion(true, loops, sk, Ft(6));
        host.StartOffset = Ft(distance - 6);
        host.EndOffset = Ft(distance);
        host.get_Parameter(BuiltInParameter.IS_VISIBLE_PARAM).Set(0);
        doc.Regenerate();
        var face = host.get_Geometry(new Options { ComputeReferences = true }).OfType<Solid>()
            .SelectMany(s => s.Faces.Cast<Face>()).OfType<PlanarFace>().Single(f => f.FaceNormal.DotProduct(axis) > .99999);
        var connector = ConnectorElement.CreatePipeConnector(doc, PipeSystemType.Fitting, face.Reference);
        doc.FamilyManager.AssociateElementParameterToFamilyParameter(
            connector.get_Parameter(BuiltInParameter.CONNECTOR_DIAMETER), diameter);
        var description = connector.get_Parameter(BuiltInParameter.RBS_CONNECTOR_DESCRIPTION);
        if (description != null && !description.IsReadOnly) description.Set(label);
        return connector;
    }
}
#endif
