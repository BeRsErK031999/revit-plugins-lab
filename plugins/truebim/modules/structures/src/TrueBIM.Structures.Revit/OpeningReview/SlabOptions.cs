#nullable enable
using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using TrueBIM.Structures.Slabs.OpeningReview;

namespace TrueBIM.Structures.Revit.OpeningReview;

internal static class SlabOptions
{
    // Resolve the unique shared definition bound in this document. Never pick
    // a same-name parameter with a different type, binding or identifier.
    private static Parameter? Field(Element type, string name, StorageType storage)
    {
        var choices = type.GetParameters(name);
        if (choices.Count == 0) return null;
        var p = choices[0];
        if (choices.Count != 1 || p.StorageType != storage || !p.IsShared ||
            SharedParameterElement.Lookup(type.Document, p.GUID)?.Id != p.Id ||
            (storage == StorageType.Integer && p.Definition.GetDataType() != SpecTypeId.Int.Integer) ||
            (storage == StorageType.Double && p.Definition.GetDataType() != SpecTypeId.Number))
            throw new InvalidOperationException($"Тип «{type.Name}». Неоднозначный параметр «{name}» или неверный тип данных. Проверьте ФОП проекта.");
        return type.get_Parameter(p.GUID);
    }

    internal static bool IsBackground(Element type)
    {
        string value = Field(type, "• Фильтр", StorageType.String)?.AsString() ?? "";
        return value.IndexOf("Перекрытия", StringComparison.OrdinalIgnoreCase) >= 0 &&
            value.IndexOf("Фоновая", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    internal static RebarShape Shape(Document d, string number)
    {
        using var shapes = new FilteredElementCollector(d);
        var found = shapes.OfClass(typeof(RebarShape)).Cast<RebarShape>()
            .Where(s => s.Name == "(Форма) " + number || s.Name == number).ToList();
        if (found.Count == 0) throw new InvalidOperationException("Загрузите в проект форму " + number + ".");
        if (found.Count > 1) throw new InvalidOperationException("Для формы " + number + " найдено два варианта. Оставьте одну согласованную форму в шаблоне.");
        return found[0];
    }

    internal static void VerifyMetre(RebarBarType type, bool created, bool background, System.Collections.Generic.List<string> warnings)
    {
        var count = Field(type, "• Тип подсчета", StorageType.Integer);
        if (count == null)
        {
            if (created) throw new InvalidOperationException("У исходного типа отсутствует «• Тип подсчета». Загрузите погонный тип обрамления из шаблона КР.");
            warnings.Add($"У «{type.Name}» нет параметра «• Тип подсчета». Сверьте погонный подсчёт в спецификации.");
        }
        else if (count.AsInteger() != 1 && (!created || count.IsReadOnly || !count.Set(1) || count.AsInteger() != 1))
            throw new InvalidOperationException($"Для «{type.Name}» требуется погонный тип подсчёта.");
        if (!created || !background) return;
        var filter = Field(type, "• Фильтр", StorageType.String);
        var factor = Field(type, "• Деталь • Коэффициент нахлеста", StorageType.Double);
        if (filter == null || filter.IsReadOnly || !filter.Set("Перекрытия • Обрамление"))
            throw new InvalidOperationException("Не удалось задать фильтр обрамления на новом типе.");
        if (factor != null && Math.Abs(factor.AsDouble() - 1) > 1e-8 && (factor.IsReadOnly || !factor.Set(1.0)))
            throw new InvalidOperationException("Не удалось задать коэффициент нахлёста на новом типе.");
        if (factor == null) warnings.Add($"У «{type.Name}» нет коэффициента нахлёста. Проверьте спецификацию.");
    }
}
