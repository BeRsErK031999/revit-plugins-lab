#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using System;
using System.Diagnostics;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using TrueBIM.App.Commands;
using AW = Autodesk.Windows;

namespace TrueBIM.App.Modules.Lagarma;

internal static class LagarmaRibbon
{
    private const string PanelName = "ТГВ · ЛАГАРМА";
    private const string PanelId = "TrueBIM_Lagarma_2021";
    private static readonly (LagarmaAction Action, Type Command, string Text, string Hint)[] Items =
    {
        (LagarmaAction.Cut, typeof(LagarmaCommand), "Нарезка труб\nпо каталогу",
            "Выберите одну или несколько труб ЛАГАРМА и нажмите «Готово». Можно заранее выделить трубы рамкой."),
        (LagarmaAction.Frame, typeof(LagarmaFrameCommand), "Нарезка\nрамкой",
            "Обведите трубы ЛАГАРМА рамкой. Расчёт и установка раструбов начнутся сразу после выбора."),
        (LagarmaAction.Pipes, typeof(LagarmaPipesCommand), "Трубы Р11",
            "Спецификация заготовок по артикулам с количеством и суммарной массой."),
        (LagarmaAction.Elbows, typeof(LagarmaElbowsCommand), "Отводы Р20",
            "Спецификация каталожных отводов по артикулам с количеством и суммарной массой."),
        (LagarmaAction.Install, typeof(LagarmaInstallCommand), "Монтаж Р11",
            "Системные длины труб, заготовки, подрезка и ориентация каждого раструба."),
        (LagarmaAction.Settings, typeof(LagarmaSettingsCommand), "Настройки",
            "Режим расчёта, минимальная длина, направление и предпросмотр.")
    };

    internal static void Register(UIControlledApplication app, string tab)
    {
        try
        {
            if (app.GetRibbonPanels(tab).Any(p => p.Name == PanelName)) return;
            AddButtons(app.CreateRibbonPanel(tab, PanelName));
            app.Idling += Attach;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Lagarma panel: {0}", ex.Message);
        }
    }

    internal static void AddButtons(RibbonPanel panel)
    {
        PushButtonData Button(int i) => ButtonData(Items[i].Action, PanelId);
        panel.AddItem(Button(0));
        panel.AddItem(Button(1));
        panel.AddStackedItems(Button(2), Button(3), Button(4));
        panel.AddItem(Button(5));
    }

    internal static PushButtonData ButtonData(LagarmaAction action, string prefix)
    {
        var item = Items.Single(x => x.Action == action);
        return new PushButtonData(prefix + action, item.Text, item.Command.Assembly.Location, item.Command.FullName)
        {
            Image = Icon(action, 16), LargeImage = Icon(action, 32), ToolTip = item.Hint
        };
    }

    internal static void Unregister(UIControlledApplication app)
    {
        app.Idling -= Attach;
        Detach();
    }

    private static AW.RibbonTab? modify;
    private static AW.RibbonPanel? contextual;
    private static ContextCommand[] handlers = Array.Empty<ContextCommand>();

    // Modify is a built-in tab. Revit 2021 changes its title and panel visibility on selection.
    // Isolate this host-specific enhancement from the supported TrueBIM panel.
    internal static void Attach(object? sender, IdlingEventArgs e)
    {
        try
        {
            var tab = AW.ComponentManager.Ribbon?.Tabs.FirstOrDefault(t => t.Id == "Modify");
            if (tab == null) return;
            if (modify != tab || contextual == null || !tab.Panels.Contains(contextual))
            {
                Detach();
                if (tab.Panels.Any(p => p.Source.Id == PanelId)) return;
                var source = new AW.RibbonPanelSource { Id = PanelId, Title = "ЛАГАРМА" };
                handlers = Items.Select(item => new ContextCommand(item.Action)).ToArray();
                AW.RibbonButton Button(int i, bool large)
                {
                    var item = Items[i];
                    var icon = Icon(item.Action, 32);
                    return new AW.RibbonButton
                    {
                        Id = PanelId + "_Context_" + item.Action, Text = item.Text, ShowText = true, ShowImage = true,
                        Image = Icon(item.Action, 16), LargeImage = icon, ToolTip = item.Hint, CommandHandler = handlers[i],
                        Size = large ? AW.RibbonItemSize.Large : AW.RibbonItemSize.Standard,
                        Orientation = large ? System.Windows.Controls.Orientation.Vertical : System.Windows.Controls.Orientation.Horizontal
                    };
                }
                source.Items.Add(Button(0, true));
                source.Items.Add(Button(1, true));
                var rows = new AW.RibbonRowPanel { SubPanelResizeStyle = AW.RibbonRowPanelResizeStyle.NeverHideText };
                for (int i = 2; i < 5; i++)
                {
                    if (i > 2) rows.Items.Add(new AW.RibbonRowBreak());
                    var small = Button(i, false);
                    small.ResizeStyle = AW.RibbonItemResizeStyles.NoResize;
                    rows.Items.Add(small);
                }
                source.Items.Add(rows);
                source.Items.Add(Button(5, true));
                contextual = new AW.RibbonPanel { Source = source, IsVisible = false, ResizeStyle = AW.RibbonResizeStyles.NeverHideText };
                modify = tab;
                tab.Panels.Add(contextual);
            }
            string title = tab.Title?.Split('|').Last().Trim() ?? "";
            bool pipes = title is "Трубы" or "Труба" or "Pipes" or "Pipe";
            if (contextual.IsVisible != pipes) contextual.IsVisible = pipes;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Lagarma ribbon: {0}", ex.Message);
            Detach();
        }
    }

    internal static void Detach()
    {
        if (contextual != null) modify?.Panels.Remove(contextual);
        modify = null;
        contextual = null;
        foreach (var command in handlers) command.Dispose();
        handlers = Array.Empty<ContextCommand>();
    }

    private sealed class ContextCommand : ICommand, IExternalEventHandler, IDisposable
    {
        private readonly LagarmaAction action;
        private readonly ExternalEvent request;
        internal ContextCommand(LagarmaAction action)
        {
            this.action = action;
            request = ExternalEvent.Create(this);
        }
        public string GetName() => "ЛАГАРМА • " + action;
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => !request.IsPending;
        public void Execute(object? parameter) => request.Raise();
        public void Execute(UIApplication application) => LagarmaActions.Run(application, action);
        public void Dispose() => request.Dispose();
    }

    private static ImageSource Icon(LagarmaAction action, int size)
    {
        var ink = new SolidColorBrush(Color.FromRgb(37, 70, 91));
        var teal = new SolidColorBrush(Color.FromRgb(0, 142, 131));
        var fill = new SolidColorBrush(Color.FromRgb(223, 244, 241));
        var drawing = new DrawingGroup();
        using (var d = drawing.Open())
        {
            void Shape(string path, Brush color, Brush? inside = null, double thickness = 2) =>
                d.DrawGeometry(inside, new Pen(color, thickness) { LineJoin = PenLineJoin.Round }, Geometry.Parse(path));
            d.DrawRectangle(Brushes.Transparent, null, new System.Windows.Rect(0, 0, 32, 32));
            switch (action)
            {
                case LagarmaAction.Cut:
                    Shape("M2,11 H11 V21 H2 Z M21,11 H30 V21 H21 Z", ink, fill);
                    Shape("M9,9 H13 V23 H9 Z M19,9 H23 V23 H19 Z", teal, teal);
                    Shape("M16,2 V8 M16,11 V15 M16,18 V22 M16,25 V30", ink);
                    break;
                case LagarmaAction.Frame:
                    Shape("M3,10 V4 H10 M14,4 H18 M22,4 H29 V10 M3,22 V28 H10 M14,28 H18 M3,14 V18 M29,14 V18", teal);
                    Shape("M7,12 H24 V18 H7 Z", ink, fill);
                    Shape("M18,16 L30,22 L25,23 L28,29 L25,30 L22,24 L18,28 Z", ink, ink, 1);
                    break;
                case LagarmaAction.Settings:
                    Shape("M3,7 H29 M3,16 H29 M3,25 H29", ink);
                    Shape("M7,4 H13 V10 H7 Z M19,13 H25 V19 H19 Z M10,22 H16 V28 H10 Z", teal, fill);
                    break;
                default:
                    Shape("M4,3 H28 V29 H4 Z M4,12 H28 M4,20 H15 M15,12 V29", ink, fill, 2.4);
                    Shape("M4,3 H28 V10 H4 Z", teal, teal);
                    if (action == LagarmaAction.Elbows) Shape("M19,15 V18 Q19,25 26,25", teal, null, 4);
                    else if (action == LagarmaAction.Pipes) Shape("M18,17 H26 M18,24 H26", teal, null, 3);
                    else Shape("M20,15 V26 M25,15 V26", teal, null, 2.4);
                    break;
            }
        }
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(size / 32d, size / 32d));
            context.DrawDrawing(drawing);
            context.Pop();
        }
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }
}
#endif
