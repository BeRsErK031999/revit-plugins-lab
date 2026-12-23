using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using TrueBIM.App.Commands;
using TrueBIM.App.Modules.Lagarma;

namespace Lagarma.Revit2021;

public sealed class Application : IExternalApplication
{
    private const string Tab = "ЛАГАРМА";
    private const string Prefix = "Lagarma2021_";
    private static readonly string Root = Path.GetDirectoryName(typeof(Application).Assembly.Location)!;
    internal static string Content(string file) => Path.Combine(Root, "Материалы", file);

    public Result OnStartup(UIControlledApplication app)
    {
        try
        {
            try { app.CreateRibbonTab(Tab); }
            catch (Autodesk.Revit.Exceptions.ArgumentException) when (app.GetRibbonPanels(Tab) != null) { }
            var help = app.CreateRibbonPanel(Tab, "Знакомство");
            help.AddItem(Extra<ExampleCommand>("Открыть\nпример", "Открыть новую копию каталога с собранной трассой.",
                "M3 9L16 2L29 9V23L16 30L3 23Z M3 9L16 16L29 9M16 16V30M9 6L23 13", true));
            help.AddItem(Extra<GuideCommand>("Как\nначать", "Открыть пошаговую инструкцию в браузере.",
                "M2 5Q10 3 16 8Q22 3 30 5V26Q23 24 16 29Q9 24 2 26Z M16 8V29 M6 11L12 13M6 16L12 18M20 13L26 11M20 18L26 16", true));
            var cut = app.CreateRibbonPanel(Tab, "Нарезка Р11");
            PushButtonData Button(LagarmaAction action) => LagarmaRibbon.ButtonData(action, Prefix);
            cut.AddItem(Button(LagarmaAction.Cut));
            cut.AddItem(Button(LagarmaAction.Frame));
            cut.AddItem(Extra<ProjectCommand>("Все трубы\nпроекта", "Проверить и нарезать все рабочие трубы ЛАГАРМА в проекте, в том числе скрытые на виде.",
                "M3 3H29V29H3Z M7 9H25M7 16H25M7 23H25 M14 6V12 M20 13V19 M11 20V26", false));
            cut.AddItem(Button(LagarmaAction.Settings));
            var schedules = app.CreateRibbonPanel(Tab, "Спецификации");
            schedules.AddItem(Button(LagarmaAction.Pipes));
            schedules.AddItem(Button(LagarmaAction.Elbows));
            schedules.AddItem(Button(LagarmaAction.Install));
            // Share the context panel ID with the legacy TrueBIM build to avoid duplicate controls.
            app.Idling += LagarmaRibbon.Attach;
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            TaskDialog.Show(Tab, "Не удалось создать вкладку ЛАГАРМА.\n" + ex.Message);
            return Result.Failed;
        }
    }

    private static PushButtonData Extra<T>(string text, string hint, string path, bool always)
    {
        var pen = new Pen(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 115, 111)), 2.2)
            { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var image = new DrawingImage(new GeometryDrawing(Brushes.Transparent, pen, System.Windows.Media.Geometry.Parse(path)));
        image.Freeze();
        var data = new PushButtonData(Prefix + typeof(T).Name, text, typeof(T).Assembly.Location, typeof(T).FullName)
        {
            Image = image, LargeImage = image, ToolTip = hint
        };
        if (always) data.AvailabilityClassName = typeof(Available).FullName;
        return data;
    }

    public Result OnShutdown(UIControlledApplication app)
    {
        LagarmaRibbon.Unregister(app);
        return Result.Succeeded;
    }
}

public sealed class Available : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication app, CategorySet selected) => true;
}

[Transaction(TransactionMode.Manual)]
public sealed class ProjectCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
        LagarmaActions.Run(data.Application, LagarmaAction.Project);
}

[Transaction(TransactionMode.Manual)]
public sealed class ExampleCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ЛАГАРМА", "Примеры");
            Directory.CreateDirectory(folder);
            string copy = Path.Combine(folder, $"ЛАГАРМА — Трасса {DateTime.Now:yyyyMMdd-HHmmss-fff}.rvt");
            File.Copy(Application.Content("ЛАГАРМА — Каталог и системные трубы.rvt"), copy);
            data.Application.OpenAndActivateDocument(copy);
            return Result.Succeeded;
        }
        catch (Exception error)
        {
            TaskDialog.Show("ЛАГАРМА", "Не удалось открыть копию каталога.\n" + error.Message);
            return Result.Cancelled;
        }
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class GuideCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Application.Content("Как начать.html")) { UseShellExecute = true });
            return Result.Succeeded;
        }
        catch (Exception error)
        {
            TaskDialog.Show("ЛАГАРМА", "Откройте «Как начать.html» из комплекта.\n" + error.Message);
            return Result.Cancelled;
        }
    }
}
