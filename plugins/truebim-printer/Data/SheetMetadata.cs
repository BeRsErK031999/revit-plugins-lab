using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
namespace MaxToolsPrint.Revit {
    internal static class SheetMetadata {
        internal const string AllTomsLabel = "Все тома";
        internal const string EmptyTomLabel = "(не задан)";
        internal sealed class NaturalStringComparer : IComparer<string>
        {
            public static readonly NaturalStringComparer Instance = new NaturalStringComparer();
            public int Compare(string left, string right)
            {
                if (ReferenceEquals(left, right)) return 0;
                if (left == null) return -1;
                if (right == null) return 1;
                int i = 0, j = 0;
                while (i < left.Length && j < right.Length)
                {
                    if (char.IsDigit(left[i]) && char.IsDigit(right[j]))
                    {
                        int endLeft = i, endRight = j;
                        while (endLeft < left.Length && char.IsDigit(left[endLeft])) endLeft++;
                        while (endRight < right.Length && char.IsDigit(right[endRight])) endRight++;
                        string runLeft = left.Substring(i, endLeft - i);
                        string runRight = right.Substring(j, endRight - j);
                        string significantLeft = runLeft.TrimStart('0');
                        string significantRight = runRight.TrimStart('0');
                        if (significantLeft.Length == 0) significantLeft = "0";
                        if (significantRight.Length == 0) significantRight = "0";
                        int comparison = significantLeft.Length.CompareTo(significantRight.Length);
                        if (comparison == 0) comparison = string.CompareOrdinal(significantLeft, significantRight);
                        if (comparison != 0) return comparison;
                        comparison = runLeft.Length.CompareTo(runRight.Length);
                        if (comparison != 0) return comparison;
                        i = endLeft; j = endRight;
                        continue;
                    }
                    int charCompare = string.Compare(left.Substring(i, 1), right.Substring(j, 1), StringComparison.CurrentCultureIgnoreCase);
                    if (charCompare != 0) return charCompare;
                    i++; j++;
                }
                return (left.Length - i).CompareTo(right.Length - j);
            }
        }

        internal static string ReadTom(ViewSheet sheet)
        {
            // Сначала читаем именно видимый параметр листа «Том».
            // Это может быть общий или параметр проекта, а не организация браузера.
            string value = ReadParameterByName(sheet, "Том");
            if (!string.IsNullOrWhiteSpace(value))
                return value;

            // Иногда имя параметра в шаблоне отличается регистром/латиницей.
            value = ReadParameterByName(sheet, "Tom");
            if (!string.IsNullOrWhiteSpace(value))
                return value;

            // Запасной вариант: внутренние/параметры организации браузера.
            value = ReadParameterByName(sheet, "Organization.ProjectBrowser.Group");
            if (!string.IsNullOrWhiteSpace(value))
                return value;

            value = ReadParameterByName(sheet, "Organization.ProjectBrowser.Group1");
            if (!string.IsNullOrWhiteSpace(value))
                return value;

            // В некоторых шаблонах параметр «Том» находится в экземпляре или типе основной надписи.
            try
            {
                Document doc = sheet.Document;
                ICollection<Element> titleBlocks = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_TitleBlocks)
                    .OwnedByView(sheet.Id)
                    .WhereElementIsNotElementType()
                    .ToElements();

                foreach (Element titleBlock in titleBlocks)
                {
                    value = ReadParameterByName(titleBlock, "Том");
                    if (!string.IsNullOrWhiteSpace(value))
                        return value;

                    value = ReadParameterByName(titleBlock, "Tom");
                    if (!string.IsNullOrWhiteSpace(value))
                        return value;

                    Element typeElement = doc.GetElement(titleBlock.GetTypeId());
                    if (typeElement != null)
                    {
                        value = ReadParameterByName(typeElement, "Том");
                        if (!string.IsNullOrWhiteSpace(value))
                            return value;

                        value = ReadParameterByName(typeElement, "Tom");
                        if (!string.IsNullOrWhiteSpace(value))
                            return value;
                    }
                }
            }
            catch
            {
                // Если в листе нет основной надписи или чтение недоступно, оставляем том пустым.
            }

            return EmptyTomLabel;
        }

        private static string ReadParameterByName(Element element, string parameterName)
        {
            if (element == null || string.IsNullOrWhiteSpace(parameterName))
                return null;

            // 1. Прямой поиск по видимому имени параметра.
            try
            {
                Parameter direct = element.LookupParameter(parameterName);
                string directValue = ReadParameterValue(element, direct);
                if (!string.IsNullOrWhiteSpace(directValue))
                    return directValue;
            }
            catch { }

            // 2. Получаем все параметры с таким именем (в проекте могут быть дубликаты).
            try
            {
                IList<Parameter> matches = element.GetParameters(parameterName);
                if (matches != null)
                {
                    foreach (Parameter parameter in matches)
                    {
                        string candidate = ReadParameterValue(element, parameter);
                        if (!string.IsNullOrWhiteSpace(candidate))
                            return candidate;
                    }
                }
            }
            catch { }

            // 3. Перебираем параметры, показанные в свойствах, и проверяем имя без учета пробелов/регистра.
            try
            {
                foreach (Parameter parameter in element.GetOrderedParameters())
                {
                    if (parameter == null || parameter.Definition == null)
                        continue;

                    if (!ParameterNameMatches(parameter.Definition.Name, parameterName))
                        continue;

                    string candidate = ReadParameterValue(element, parameter);
                    if (!string.IsNullOrWhiteSpace(candidate))
                        return candidate;
                }
            }
            catch { }

            // 4. Полный перебор всех параметров элемента.
            foreach (Parameter parameter in element.Parameters)
            {
                if (parameter == null || parameter.Definition == null)
                    continue;

                if (!ParameterNameMatches(parameter.Definition.Name, parameterName))
                    continue;

                string candidate = ReadParameterValue(element, parameter);
                if (!string.IsNullOrWhiteSpace(candidate))
                    return candidate;
            }

            // 5. Поиск через определения параметров проекта (BindingMap).
            // Это полезно для общих/проектных параметров, связанных с категорией листов.
            try
            {
                DefinitionBindingMapIterator iterator = element.Document.ParameterBindings.ForwardIterator();
                iterator.Reset();
                while (iterator.MoveNext())
                {
                    Definition definition = iterator.Key;
                    if (definition == null || !string.Equals(
                        NormalizeParameterName(definition.Name), NormalizeParameterName(parameterName),
                        StringComparison.OrdinalIgnoreCase))
                        continue;

                    Parameter boundParameter = element.get_Parameter(definition);
                    string candidate = ReadParameterValue(element, boundParameter);
                    if (!string.IsNullOrWhiteSpace(candidate))
                        return candidate;
                }
            }
            catch { }

            return null;
        }

        private static string NormalizeParameterName(string name)
        {
            // Убираем пробелы, маркеры и скрытые символы, которые могут отображаться
            // перед именем параметра в палитре свойств Revit (например, "• Том").
            string source = (name ?? string.Empty)
                .Replace('\u00A0', ' ')
                .Replace("\u200B", string.Empty)
                .Replace("\uFEFF", string.Empty);
            return new string(source.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        }

        private static bool ParameterNameMatches(string actualName, string requestedName)
        {
            string actual = NormalizeParameterName(actualName);
            string requested = NormalizeParameterName(requestedName);
            if (actual == requested)
                return true;

            // Для пользовательского параметра "Том" допускаем подпись с маркером
            // или дополнительным текстом, например "• Том" / "Том листа".
            if (requested == "том" || requested == "tom")
                return actual.Contains(requested);

            return false;
        }

        private static string ReadParameterValue(Element element, Parameter parameter)
        {
            if (parameter == null)
                return null;

            string value = null;
            try { value = parameter.AsString(); }
            catch { }

            if (string.IsNullOrWhiteSpace(value))
            {
                try { value = parameter.AsValueString(); }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(value) && parameter.StorageType == StorageType.ElementId)
            {
                try
                {
                    ElementId id = parameter.AsElementId();
                    if (id != null && id != ElementId.InvalidElementId)
                    {
                        Element referenced = element.Document.GetElement(id);
                        if (referenced != null)
                            value = referenced.Name;
                    }
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(value) && parameter.StorageType == StorageType.Integer)
            {
                try
                {
                    if (parameter.HasValue)
                        value = parameter.AsInteger().ToString(CultureInfo.InvariantCulture);
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(value) && parameter.StorageType == StorageType.Double)
            {
                try
                {
                    if (parameter.HasValue)
                        value = parameter.AsDouble().ToString(CultureInfo.InvariantCulture);
                }
                catch { }
            }

            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

    }
}
