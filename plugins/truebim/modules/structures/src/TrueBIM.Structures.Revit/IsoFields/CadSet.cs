using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace TrueBIM.Structures.Revit.IsoFields
{
    // One immutable identity and one placement for every direction. Store the
    // complete manifest with each instance so a deleted direction can be restored.
    internal sealed class CadSet
    {
        public Guid Id = Guid.NewGuid();
        public string[] Files = Array.Empty<string>();
        public double Unit;
        public List<GripEdit> Edits = new();
        public Dictionary<int, string> Copies = new();
        public string Linked(int i) => Copies.TryGetValue(i, out var copy) ? copy : Files[i];
        public bool ByPoints, Proportional;
        public string[] Points = new string[6];
        public double Turn, Factor = 1, Dz;
        public int Transparency;
        public string Label => Files.Length == 1 ? Path.GetFileName(Files[0]) : new DirectoryInfo(Path.GetDirectoryName(Files[0])).Name + " · 6 DXF";
        public override string ToString() => Label + "   —   " + Path.GetDirectoryName(Files[0]);

        public CadRegistration Registration()
        {
            CadRegistration basis;
            if (ByPoints)
            {
                basis = CadRegistration.Fit(Point(0), Point(2), Point(1), Point(3), Proportional);
                if (string.IsNullOrWhiteSpace(Points[4]) != string.IsNullOrWhiteSpace(Points[5]))
                    throw new InvalidDataException("Для проверки заполните обе точки C или очистите обе.");
                if (!string.IsNullOrWhiteSpace(Points[4])) { Point(4); Point(5); }
            }
            else basis = new CadRegistration(default, Turn * Math.PI / 180, Factor);
            return new CadRegistration(basis.Offset + new CadPoint(0, 0, Dz), basis.Angle, basis.Scale);
        }

        public CadPoint Point(int i)
        {
            if (string.IsNullOrWhiteSpace(Points[i]))
                throw new InvalidDataException("Укажите точку " + "ABC"[i / 2] + (i % 2 == 0 ? " на чертеже." : " в модели."));
            return CadPoint.Parse(Points[i]);
        }

        public string Summary(CadRegistration r)
        {
            string s = $"Поворот {r.Angle * 180 / Math.PI:0.###}°    Масштаб {r.Scale:0.######}    Сдвиг XYZ, мм   {r.Offset}";
            if (!ByPoints) return s;
            s += $"\nОтклонение B   {(r.Forward(Point(2))-Point(3)).Length:0.##} мм";
            if (!string.IsNullOrWhiteSpace(Points[4])) s += $"      C   {(r.Forward(Point(4))-Point(5)).Length:0.##} мм";
            return s;
        }

        public string Serialize()
        {
            return new XElement("cad", new XAttribute("id", Id), new XAttribute("unit", Unit),
                new XAttribute("points", ByPoints), new XAttribute("fit", Proportional),
                new XAttribute("turn", Turn), new XAttribute("factor", Factor), new XAttribute("dz", Dz),
                new XAttribute("transparency", Transparency),
                Files.Select(f => new XElement("file", f)), Points.Select(p => new XElement("point", p)),
                Edits.Select(edit => edit.Write()), Copies.Select(pair => new XElement("copy", new XAttribute("index", pair.Key), pair.Value)))
                .ToString(SaveOptions.DisableFormatting);
        }

        public static CadSet Read(string xml)
        {
            var n = XElement.Parse(xml);
            var set = new CadSet
            {
                Id = (Guid)n.Attribute("id"), Unit = (double)n.Attribute("unit"),
                ByPoints = (bool)n.Attribute("points"), Proportional = (bool)n.Attribute("fit"),
                Turn = (double)n.Attribute("turn"), Factor = (double)n.Attribute("factor"),
                Dz = (double)n.Attribute("dz"), Transparency = (int)n.Attribute("transparency"),
                Files = n.Elements("file").Select(f => f.Value).ToArray(),
                Edits = n.Elements("grip").Select(GripEdit.Read).ToList(),
                Copies = n.Elements("copy").ToDictionary(c => (int)c.Attribute("index"), c => c.Value),
                Points = n.Elements("point").Select(p => p.Value).ToArray()
            };
            if (set.Files.Length is not (1 or 6) || set.Points.Length != 6 ||
                set.Files.Distinct(StringComparer.OrdinalIgnoreCase).Count() != set.Files.Length)
                throw new InvalidDataException("Повреждён состав связей САПР.");
            return set;
        }
    }
}
