using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrueBIM.App.Modules.Acoustics;

// SI units, except where a field explicitly indicates mm. No API objects in snapshots.
public sealed class Zone
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Level { get; set; } = "";
    public double Area { get; set; }
    public double Volume { get; set; }
    public double Base { get; set; }
    public double Height { get; set; }
    public string Info { get; set; } = "";
    public List<List<XY>> Loops { get; set; } = new();
    public List<Tri> Footprint { get; set; } = new();
    public List<Side> Sides { get; set; } = new();
    [JsonIgnore] public string Label => $"{Name}  ·  {Level}  [{Key}]";
}

public sealed class Emitter
{
    public bool On { get; set; } = true;
    public string Zone { get; set; } = "";
    public string Name { get; set; } = "";
    public string Device { get; set; } = "";
    public int Count { get; set; } = 1;
    public double Percent { get; set; } = 100;
    public double? Distance { get; set; }
    public double Correction { get; set; }
    public string Id { get; set; } = "";
    // Optional absolute model position. The user can override the acoustic distance.
    public double? X { get; set; }
    public double? Y { get; set; }
    public double? Z { get; set; }
}

public sealed class Device
{
    public string Model { get; set; } = "";
    public string Match { get; set; } = "";
    public string Power { get; set; } = ""; // eight unweighted Lw bands, not dBA.
    public double? TotalA { get; set; }
    public string Reference { get; set; } = "";
    public bool Analogue { get; set; } = true;
}

public sealed class AssemblyData
{
    public string Name { get; set; } = "";
    public string Match { get; set; } = "";
    public double? Density { get; set; }
    public double? K { get; set; }
    public string Spectrum { get; set; } = "";
    public string Impact { get; set; } = "";
    public string Reference { get; set; } = "";
    public bool Analogue { get; set; } = true;
}

public sealed class Protection
{
    public string Name { get; set; } = "";
    public string Where { get; set; } = "Стена";
    public double Mm { get; set; }
    public double GainRw { get; set; }
    public double DropLn { get; set; }
    public string GainBands { get; set; } = "";
    public string Reference { get; set; } = "";
}

public sealed class Criterion
{
    public string Name { get; set; } = "";
    public string Limits { get; set; } = "";
    public double? Equivalent { get; set; }
    public double? Peak { get; set; }
    public double? MinRw { get; set; }
    public double? MaxLn { get; set; }
    public double? MaxWm { get; set; }
    public string Basis { get; set; } = "";
}

public sealed class Library
{
    public List<Device> Devices { get; set; } = new();
    public List<AssemblyData> Materials { get; set; } = new();
    public List<Criterion> Criteria { get; set; } = new();
    public List<Protection> Solutions { get; set; } = new();

    public static Library Standard()
    {
        const string sp = "СП 51.13330.2011, табл. 1, поз. ";
        const string sp275 = "СП 275.1325800.2016, п. 9.1, табл. 7–9. Сверить материал и плотность";
        return new Library
        {
            Criteria =
            {
                new() { Name="Офис · оборудование", Limits="66 56 49 44 40 37 35 33", Equivalent=45, Peak=60, MaxWm=70, Basis=sp+"13, −5 дБ. Общественное здание, непостоянная вибрация, СанПиН 1.2.3685-21 п. 115" },
                new() { Name="Учебный кабинет · оборудование", Limits="58 47 40 34 30 27 25 23", Equivalent=35, Peak=50, MaxWm=70, Basis=sp+"7, −5 дБ. Общественное здание, непостоянная вибрация, п. 115" },
                new() { Name="Жилая комната · день", Limits="63 52 45 39 35 32 30 28", Equivalent=40, Peak=55, Basis=sp+"9, 07–23, без поправок. Проверить ограничения размещения отдельно" },
                new() { Name="Жилая комната · ночь", Limits="55 44 35 29 25 22 20 18", Equivalent=30, Peak=45, Basis=sp+"9, 23–07, без поправок. Проверить ограничения размещения отдельно" }
            },
            Devices =
            {
                new() { Model="Wilo BL 65/140-7,5/2", Match="65/140-7,5/2", Power="70 67.9 68.8 68.4 72.6 73 67.4 61.8", TotalA=78, Reference="Wilo 2121166, Acoustics, снята коррекция A. Допуск +3 дБ задаётся отдельно" },
                new() { Model="Panasonic S-36PK2E5B · высокая", Match="S-36PK2E5B", TotalA=51, Reference="Panasonic ACXF55-11460, с. 11" },
                new() { Model="Panasonic S-36PK2E5B · низкая", TotalA=43, Reference="Panasonic ACXF55-11460, с. 11" },
                new() { Model="Вентилятор FP.C35.022A2", Match="FP.C35.022A2", TotalA=92.4, Reference="LM DUCT Q, диагр. 2, 1260 Па. Для канала нужен расчёт затухания" }
            },
            Materials =
            {
                new() { Name="Железобетон", Match="бетон", Density=2500, K=1, Reference=sp275 },
                new() { Name="Кирпич", Match="кирпич", Density=1600, K=1.1, Reference=sp275 },
                new() { Name="Газобетон D600", Match="газобетон", Density=600, K=1.7, Reference=sp275 },
                new() { Name="ГКЛ", Match="гкл", Reference="Заполнить спектр системы с каркасом и заполнением" },
                new() { Name="Многослойная", Reference="Указать протокол всей конструкции" },
                new() { Name="Дверь", Reference="Требуется протокол дверного блока с уплотнениями" },
                new() { Name="Витраж", Reference="Требуется протокол остекления с профилем" },
                new() { Name="Окно", Reference="Требуется протокол оконного блока" },
                new() { Name="Открытый проём", Spectrum="0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0", Reference="Свободное сечение. Приближение τ = 1" }
            },
            Solutions =
            {
                new() { Name="ЗИПС-Вектор", Where="Стена", Mm=53, GainRw=12, Reference="acoustic.ru/productions/zips/vektor/ · нижняя граница заявленного диапазона, проверить основание" },
                new() { Name="ЗИПС-Модуль", Where="Стена", Mm=83, GainRw=16, Reference="Альбом Acoustic Group AG.Z-202, стена от 80 мм, проверить основание" }
            }
        };
    }

    public static string Match<T>(IEnumerable<T> rows, string text, Func<T, string> pattern, Func<T, string> code)
    {
        var found = rows.Where(x => !string.IsNullOrWhiteSpace(pattern(x)) &&
            text.IndexOf(pattern(x).Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
            .OrderByDescending(x => pattern(x).Trim().Length).ToArray();
        if (found.Length == 0 || (found.Length > 1 && pattern(found[0]).Trim().Length == pattern(found[1]).Trim().Length)) return "";
        return code(found[0]);
    }

    public void Validate()
    {
        foreach (var names in new[] { Devices.Select(x=>x.Model), Materials.Select(x=>x.Name),
                     Criteria.Select(x=>x.Name), Solutions.Select(x=>x.Name) })
            if (names.GroupBy(x => x?.Trim(), StringComparer.OrdinalIgnoreCase).Any(g => string.IsNullOrWhiteSpace(g.Key) || g.Count() > 1))
                throw new FormatException("Справочник содержит пустые или повторяющиеся коды.");
        foreach (var s in Solutions)
            if (s.Mm <= 0 || s.GainRw < 0 || s.DropLn < 0 || string.IsNullOrWhiteSpace(s.Reference))
                throw new FormatException("Проверьте толщину, эффект и источник решения " + s.Name);
    }
}

public sealed class Part
{
    public string Pair { get; set; } = "";
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Material { get; set; } = "";
    public double Area { get; set; }
    public string Notes { get; set; } = "";
}

// One directed pair. All optional spectra are ordered, in Hz, as displayed in the editor.
public sealed class PathCase : System.ComponentModel.INotifyPropertyChanged
{
    public string Key { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Kind { get; set; } = "Перекрытие";
    public string Element { get; set; } = "";
    public string Layers { get; set; } = "";
    public double Area { get; set; }
    public double Thickness { get; set; }
    public string Material { get; set; } = "";
    public string Criterion { get; set; } = "";
    public double? Distance { get; set; }
    public double? ReceiverDistance { get; set; }
    public double? SourceB { get; set; }
    public double? ReceiverB { get; set; }
    public string EffectiveR { get; set; } = "";
    public string FlankR { get; set; } = "";
    public string Structural { get; set; } = "";
    public string Duct { get; set; } = "";
    public string Other { get; set; } = "";
    public double? Maximum { get; set; }
    public string Impact { get; set; } = "";
    public string Wm { get; set; } = "";
    public string Speed { get; set; } = "";
    public double? VibrationLoss { get; set; }
    private bool verified;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public bool Verified
    {
        get => verified;
        set
        {
            if (verified == value) return;
            verified = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Verified)));
        }
    }
    public bool NoVibration { get; set; }
    public bool NoImpact { get; set; }
    public string Basis { get; set; } = "";
    public string Warning { get; set; } = "";
    public string Junctions { get; set; } = "";
    [JsonIgnore] public string Label => $"{From} → {To} · {Kind} · {Key}";
}

public sealed class Study
{
    public string Project { get; set; } = "";
    public Library Library { get; set; } = Library.Standard();
    public List<Zone> Rooms { get; set; } = new();
    public List<Emitter> Sources { get; set; } = new();
    public List<PathCase> Pairs { get; set; } = new();
    public List<Part> Inserts { get; set; } = new();
    public List<string> Notes { get; set; } = new();
    public List<string> ModelIssues { get; set; } = new();
    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
    public static Study Load(string json)
    {
        var s = JsonSerializer.Deserialize<Study>(json) ?? throw new FormatException("Пустой расчёт.");
        s.Library.Validate();
        if (s.Rooms.Any(z => string.IsNullOrWhiteSpace(z.Key)) || s.Rooms.GroupBy(z => z.Key).Any(g => g.Count() != 1)
            || s.Pairs.Any(p => string.IsNullOrWhiteSpace(p.Key)) || s.Pairs.GroupBy(z => z.Key).Any(g => g.Count() != 1))
            throw new FormatException("Проверьте идентификаторы помещений и пар.");
        return s;
    }
}
