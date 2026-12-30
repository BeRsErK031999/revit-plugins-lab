namespace TrueBIM.App.Modules.Acoustics;

public static class Example
{
    // A fictitious two-room exercise. Never associated with an active Revit project.
    public static Study Create()
    {
        var study = new Study { Project = "Учебный пример · два помещения" };
        study.Rooms.Add(new Zone { Key = "A", Name = "Машинное помещение", Area = 40, Volume = 120, Height = 3, Level = "1" });
        study.Rooms.Add(new Zone { Key = "B", Name = "Кабинет", Area = 20, Volume = 80, Height = 4, Base = 3.25, Level = "2" });
        study.Sources.Add(new Emitter { Zone = "A", Name = "Агрегаты", Count = 2, Device = study.Library.Devices[0].Model, Correction = 3 });
        var pair = new PathCase
        {
            Key = "A→B",
            From = "A",
            To = "B",
            Kind = "Перекрытие",
            Distance = 3,
            ReceiverDistance = 2,
            Area = 12,
            Thickness = 250,
            Material = "Железобетон",
            Criterion = study.Library.Criteria[0].Name,
            Basis = "Учебная модель. Источник по аналогу. Жёсткие Т-стыки без проёмов. Проверить корпус, трубы и режимы.",
            Speed = "0,08 0,07 0,08",
            VibrationLoss = 0
        };
        var paths = new List<string>();
        double m = Math.Log10(625.0 / 500);
        string bend = Spectrum.F(5.7 + 5.7 * m * m), straight = Spectrum.F(5.7 + 14.1 * m + 5.7 * m * m);
        foreach (var length in new[] { 3, 4, 3, 4 })
        {
            paths.Add($"{length}/{bend}/Железобетон/250/Железобетон/200");
            paths.Add($"{length}/{bend}/Железобетон/200/Железобетон/250");
            paths.Add($"{length}/{straight}/Железобетон/200/Железобетон/200");
        }
        pair.Junctions = string.Join(";", paths);
        study.Pairs.Add(pair);
        study.Notes.Add("Демонстрационные исходные данные. Для загрузки реального проекта нажмите «Прочитать модель».");
        return study;
    }
}
