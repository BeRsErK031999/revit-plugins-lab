#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;

namespace TrueBIM.App.Modules.Lagarma;

internal sealed class CutSettings
{
    internal Mode Mode;
    internal double Minimum = 150;
    internal bool Reverse;
    internal bool OpenAtStart;
    internal bool Preview;

    private static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
#if LAGARMA_STANDALONE
        "Lagarma", "Revit2021.xml");
#else
        "TrueBIM", "Lagarma", "Revit2021.xml");
#endif

    internal void Apply(Section s)
    {
        s.Mode = Mode;
        s.Minimum = Minimum;
        s.Reverse = Reverse;
        // Conflicting fitting hints alone do not block a straight segment.
        s.OpeningAtB = s.RequiredOpening ?? (Math.Abs(s.B.Z - s.A.Z) * 304.8 > .001 ? s.B.Z > s.A.Z : !OpenAtStart);
        s.Recalculate();
    }

    internal static CutSettings Load()
    {
        if (!File.Exists(FileName)) return new CutSettings();
        try
        {
            var root = XElement.Load(FileName);
            var result = new CutSettings
            {
                Mode = (Mode)(int)root.Attribute("mode")!,
                Minimum = (double)root.Attribute("minimum")!,
                Reverse = (bool)root.Attribute("reverse")!,
                OpenAtStart = (bool)root.Attribute("openAtStart")!,
                Preview = (bool)root.Attribute("preview")!
            };
            if (Enum.IsDefined(typeof(Mode), result.Mode) && result.Minimum > 0 && result.Minimum <= 3000) return result;
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Lagarma: {0}", ex.Message); }
        return new CutSettings { Preview = true };
    }

    internal void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        new XElement("cut", new XAttribute("mode", (int)Mode), new XAttribute("minimum", Minimum),
            new XAttribute("reverse", Reverse), new XAttribute("openAtStart", OpenAtStart),
            new XAttribute("preview", Preview)).Save(FileName);
    }
}

internal sealed class LagarmaDialog : Window
{
    private readonly StackPanel form = new() { Margin = new Thickness(24, 18, 24, 22) };
    private readonly TextBlock error = new() { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
    private readonly Button submit = new() { IsDefault = true, MinWidth = 104, Height = 34, Foreground = Brushes.White,
        Background = new SolidColorBrush(Color.FromRgb(0, 100, 91)), BorderThickness = new Thickness(0) };
    private readonly TextBox name = new();
    private readonly CheckBox record = new();
    internal bool Record => record.IsChecked == true;
    internal string ScheduleName => name.Text.Trim();

    private LagarmaDialog(string title, string action)
    {
        Title = "ЛАГАРМА";
        Width = 480;
        MaxHeight = SystemParameters.WorkArea.Height - 36;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        Background = Brushes.White;
        Content = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        submit.Content = action;
        form.Children.Add(new TextBlock { Text = title, FontSize = 21, FontWeight = FontWeights.SemiBold });
    }

    private void Label(string text, bool hint = false) => form.Children.Add(new TextBlock
    {
        Text = text, Margin = new Thickness(0, 11, 0, 5), TextWrapping = TextWrapping.Wrap,
        FontSize = hint ? 13 : 14, Foreground = hint ? Brushes.SlateGray : Brushes.Black
    });

    private T Field<T>(string text, T control) where T : Control
    {
        Label(text);
        control.MinHeight = 32;
        control.Padding = new Thickness(8, 4, 6, 4);
        form.Children.Add(control);
        return control;
    }

    private void Finish()
    {
        form.Children.Add(error);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 17, 0, 0) };
        actions.Children.Add(new Button { IsCancel = true, Content = "Отмена", Height = 34, MinWidth = 94, Margin = new Thickness(0, 0, 10, 0) });
        actions.Children.Add(submit);
        form.Children.Add(actions);
    }

    internal LagarmaDialog(CutSettings s) : this("Нарезка труб по каталогу Р11", "Сохранить")
    {
        ComboBox Choice(string text, int index, params string[] choices) =>
            Field(text, new ComboBox { ItemsSource = choices, SelectedIndex = index });
        var mode = Choice("Приоритет раскладки", (int)s.Mode, "Меньше стыков", "Меньше отходов", "Только целые трубы");
        var min = Field("Минимум после подрезки, мм", new TextBox { Text = s.Minimum.ToString(CultureInfo.CurrentCulture) });
        void Sync() => min.IsEnabled = mode.SelectedIndex != (int)Mode.Whole;
        mode.SelectionChanged += (_, _) => Sync();
        Sync();
        var reverse = Choice("Откуда откладывать целые трубы", s.Reverse ? 1 : 0, "От начала оси (A)", "От конца оси (B)");
        var opening = Choice("Куда направить раструб на горизонтали", s.OpenAtStart ? 1 : 0, "К концу оси (B)", "К началу оси (A)");
        Label("Сначала учитывается поток Revit, затем согласованные направления фитингов. Если направление неизвестно, на уклоне раструб обращён вверх, на горизонтали действует выбранное правило.", true);
        var preview = new CheckBox { Content = "Показывать расчёт перед нарезкой", IsChecked = s.Preview, Margin = new Thickness(0, 10, 0, 8) };
        form.Children.Add(preview);
        submit.Click += (_, _) =>
        {
            if (!double.TryParse(min.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double n) || !(n > 0 && n <= 3000))
            {
                if (min.IsEnabled) { error.Text = "Введите длину больше 0 и не более 3000 мм."; return; }
                n = s.Minimum;
            }
            s.Mode = (Mode)mode.SelectedIndex;
            s.Minimum = n;
            s.Reverse = reverse.SelectedIndex == 1;
            s.OpenAtStart = opening.SelectedIndex == 1;
            s.Preview = preview.IsChecked == true;
            DialogResult = true;
        };
        Finish();
    }

    internal LagarmaDialog(ScheduleKind kind, string initial, HashSet<string> existing, int manual)
        : this(kind == ScheduleKind.Elbows ? "Спецификация отводов Р20" :
            kind == ScheduleKind.Pipes ? "Спецификация труб Р11" : "Монтажная ведомость Р11", "Создать")
    {
        Label(kind == ScheduleKind.Elbows ? "Каталожные отводы проекта по артикулам. Образцы из комплекта и отводы с неверным углом исключены." :
            kind == ScheduleKind.Pipes ? "Все учтённые трубы проекта по артикулам заготовок. Раструбы входят в комплект трубы." :
            "Установленные длины по каждому отрезку, заготовки, подрезка и ориентация раструбов.", true);
        Field("Название спецификации", name);
        if (manual != 0)
        {
            record.Content = "Включить также выделенные ручные отрезки (" + manual + ")";
            record.Margin = new Thickness(0, 15, 0, 6);
            form.Children.Add(record);
            Label("Для них будут записаны параметры заказа без изменения геометрии. Максимальная длина отрезка 3000 мм.", true);
        }
        name.TextChanged += (_, _) =>
        {
            error.Text = ScheduleName.Length == 0 ? "Укажите название." :
                existing.Contains(ScheduleName) ? "Это название уже занято. Укажите другое." :
                !Autodesk.Revit.DB.NamingUtils.IsValidName(ScheduleName) ? "В названии есть недопустимые символы." : "";
            submit.IsEnabled = error.Text.Length == 0;
        };
        string candidate = initial;
        for (int i = 2; existing.Contains(candidate); i++) candidate = initial + " (" + i + ")";
        name.Text = candidate;
        ContentRendered += (_, _) => { name.Focus(); name.SelectAll(); };
        submit.Click += (_, _) => DialogResult = true;
        Finish();
    }
}
#endif
