using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using TrueBIM.App.Modules.ActivityContext;
using TrueBIM.App.Modules.BimTools.FamilyManager.UI;
using TrueBIM.App.Modules.ScheduleColumnCollapse.Services;
using TrueBIM.App.Modules.ViewVisibility.UI;
using TrueBIM.App.Modules.SelectionBox;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.Services.Runtime;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App;

public sealed class App : IExternalApplication
{
    private const string TabName = "TrueBIM";
    private readonly RevitActivityMonitor activity = new();
    private Action? syncSection;
    private void OnSectionIdle(object? sender, IdlingEventArgs args) => syncSection?.Invoke();
    private static readonly RibbonTabLogo TabLogo = new(TabName);

    public Result OnStartup(UIControlledApplication application)
    {
        NetFrameworkAssemblyResolver.Register();
        application.ViewActivated += OnViewActivated;
#if TRUEBIM_STRUCTURES
        StructuresRuntime.Start(application);
#endif

        try
        {
            application.CreateRibbonTab(TabName);
        }
        catch
        {
            // Revit throws if the tab already exists.
        }

        var selector = (ComboBox)application.CreateRibbonPanel(TabName, "Раздел")
            .AddItem(new ComboBoxData("TrueBIM_ActiveSection"));
        var panels = RibbonGroups.VisiblePanels().ToArray();
        var shortcuts = RibbonSections.Shortcuts(panels).ToArray();
        var sections = new Dictionary<string, RibbonPanel>();
        RibbonItem? menu = null;
        RibbonItem? structures = null;
        foreach (TrueBimRibbonPanelDefinition definition in panels.Concat(shortcuts))
        {
            RibbonPanel panel = application.CreateRibbonPanel(TabName, definition.Name);
#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
            if (definition.Name == TrueBimRibbon.LagarmaPanelName)
            {
                // In the shared add-in these buttons belong exclusively to ТГВ.
                // Registering the standalone hook would also add them to Modify | Pipes.
                sections.Add(TrueBimRibbon.TgvPanelName, panel);
                if (definition.Buttons.Count == 6)
                {
                    Modules.Lagarma.LagarmaRibbon.AddButtons(panel);
                    continue;
                }
            }
#endif
            if (definition.Name == TrueBimRibbon.IszhPanelName || shortcuts.Contains(definition))
                sections.Add(definition.Name, panel);
            if (definition.IsStacked && definition.Buttons.Count > 1)
            {
                AddStackedButtons(panel, definition.Buttons);
            }
            else
            {
                foreach (TrueBimRibbonButtonDefinition button in definition.Buttons)
                {
#if TRUEBIM_STRUCTURES
                    if (button.Name == "TrueBIM_StructuresMenu" && !StructuresRuntime.Ready) continue;
#endif
                    var item = panel.AddItem(CreateButtonData(button));
                    if (button.Name == "TrueBIM_StructuresMenu") structures = item;
                    InitializeButton(item, button);
                    if (button.Name == "TrueBIM_DisciplinesMenu") menu = item;
                }
            }
        }

        syncSection = RibbonSections.Bind(selector, sections, menu, structures);
        application.Idling += OnSectionIdle;
        RegisterFamilyManagerPane(application);
        // Revit can still replace the tab headers during startup, including on the home screen.
        application.Idling += OnFirstIdle;
        activity.Start(application);
#if TRUEBIM_SLAB_OPENINGS
        Modules.SlabReinforcement.SlabDialogSession.Start(application.ControlledApplication);
#endif
        return Result.Succeeded;

        void OnFirstIdle(object? sender, IdlingEventArgs args)
        {
            application.Idling -= OnFirstIdle;
            TabLogo.EnsureVisible();
        }
    }

    public Result OnShutdown(UIControlledApplication application)
    {
#if TRUEBIM_SLAB_OPENINGS
        Modules.SlabReinforcement.SlabDialogSession.Stop(application.ControlledApplication);
#endif
#if TRUEBIM_STRUCTURES
        StructuresRuntime.Stop(application);
#endif
        activity.Stop(application);
        Commands.SumParametersCommand.Shutdown();
        application.Idling -= OnSectionIdle;
        syncSection = null;
        SelectionBoxRequest.CancelPending();
        application.ViewActivated -= OnViewActivated;
        TabLogo.Detach();
        ScheduleActiveViewTracker.Clear();
        NetFrameworkAssemblyResolver.Unregister();

        return Result.Succeeded;
    }

    private static void OnViewActivated(object? sender, ViewActivatedEventArgs args)
    {
        TabLogo.EnsureVisible();
        try
        {
            ScheduleActiveViewTracker.CaptureActivatedView(args.CurrentActiveView);
            SelectionBoxViews.Record(args.CurrentActiveView);
            ViewVisibilityRibbonState.Update(args.CurrentActiveView?.Document, args.CurrentActiveView);
        }
        catch
        {
        }
    }

    private static void AddStackedButtons(
        RibbonPanel panel,
        IReadOnlyList<TrueBimRibbonButtonDefinition> buttons)
    {
        if (buttons.Count >= 6)
        {
            AddStackedButtons(panel, buttons.Take(3).ToArray());
            AddStackedButtons(panel, buttons.Skip(3).ToArray());
            return;
        }
        // Keep the existing first stack; the Views panel now has a third item in its second stack.
        if (buttons.Count is 4 or 5)
        {
            AddStackedButtons(panel, buttons.Take(2).ToArray());
            AddStackedButtons(panel, buttons.Skip(2).ToArray());
            return;
        }

        IList<RibbonItem> items = buttons.Count switch
        {
            2 => panel.AddStackedItems(CreateButtonData(buttons[0]), CreateButtonData(buttons[1])),
            3 => panel.AddStackedItems(CreateButtonData(buttons[0]), CreateButtonData(buttons[1]), CreateButtonData(buttons[2])),
            _ => throw new InvalidOperationException("A ribbon stack must contain two or three buttons.")
        };

        for (int index = 0; index < items.Count; index++)
        {
            InitializeButton(items[index], buttons[index]);
        }
    }

    private static RibbonItemData CreateButtonData(TrueBimRibbonButtonDefinition button)
    {
        return button.IsPulldown
            ? new PulldownButtonData(button.Name, button.Text)
            : CreatePushButtonData(button);
    }

    private static void InitializeButton(RibbonItem ribbonItem, TrueBimRibbonButtonDefinition button)
    {
        if (button.PanelName == TrueBimRibbon.IszhPanelName && ribbonItem is PushButton command &&
            Modules.Iszh.IszhGuide.ForButton(button.Name) is string help)
        {
            try
            {
                command.SetContextualHelp(new ContextualHelp(ContextualHelpType.Url, help));
                command.ToolTip = button.Tooltip + "\nF1 — методичка со снимками экрана.";
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException e)
            {
                System.Diagnostics.Trace.WriteLine("TrueBIM ИСЖ · " + e.Message);
            }
        }
        if (ribbonItem is not PulldownButton pulldown)
        {
            return;
        }

        pulldown.Image = IconFactory.CreateImage(button.Icon, TrueBimTheme.IconSizeRibbonSmall);
        pulldown.LargeImage = IconFactory.CreateImage(button.Icon, TrueBimTheme.IconSizeRibbon);
        pulldown.ToolTip = button.Tooltip;
        pulldown.LongDescription = button.LongDescription;
        if (string.Equals(button.Name, "TrueBIM_ViewVisibility", StringComparison.Ordinal))
        {
            ViewVisibilityRibbonState.RegisterPulldown(pulldown);
        }

        foreach (TrueBimRibbonPulldownItemDefinition item in button.Items)
        {
            if (item.BeginsGroup)
            {
                pulldown.AddSeparator();
            }

            PushButton pushButton = pulldown.AddPushButton(CreatePushButtonData(item));
            if (string.Equals(button.Name, "TrueBIM_ViewVisibility", StringComparison.Ordinal))
            {
                ViewVisibilityRibbonState.RegisterItem(item, pushButton);
            }
        }
    }

    private static PushButtonData CreatePushButtonData(TrueBimRibbonButtonDefinition button)
    {
        PushButtonData buttonData = new(
            button.Name,
            button.Text,
            typeof(App).Assembly.Location,
            button.CommandClassName);
        buttonData.Image = IconFactory.CreateImage(button.Icon, TrueBimTheme.IconSizeRibbonSmall);
        buttonData.LargeImage = IconFactory.CreateImage(button.Icon, TrueBimTheme.IconSizeRibbon);
        buttonData.ToolTip = button.Tooltip;
        buttonData.LongDescription = button.LongDescription;
        if (!string.IsNullOrWhiteSpace(button.AvailabilityClassName))
        {
            buttonData.AvailabilityClassName = button.AvailabilityClassName;
        }

        return buttonData;
    }

    private static PushButtonData CreatePushButtonData(TrueBimRibbonPulldownItemDefinition item)
    {
        PushButtonData buttonData = new(
            item.Name,
            item.Text,
#if TRUEBIM_STRUCTURES
            item.CommandClassName.StartsWith(StructuresRuntime.Namespace, StringComparison.Ordinal)
                ? StructuresRuntime.Path : typeof(App).Assembly.Location,
#else
            typeof(App).Assembly.Location,
#endif
            item.CommandClassName);
        buttonData.Image = IconFactory.CreateImage(item.Icon, TrueBimTheme.IconSizeRibbonSmall);
        buttonData.LargeImage = IconFactory.CreateImage(item.Icon, TrueBimTheme.IconSizeRibbon);
        buttonData.ToolTip = item.Tooltip;
        buttonData.LongDescription = item.LongDescription;
        if (!string.IsNullOrWhiteSpace(item.AvailabilityClassName))
        {
            buttonData.AvailabilityClassName = item.AvailabilityClassName;
        }

        return buttonData;
    }

    private static void RegisterFamilyManagerPane(UIControlledApplication application)
    {
        try
        {
            FamilyManagerDockablePaneProvider.Register(application);
        }
        catch (Exception exception)
        {
            FileTrueBimLogger logger = new(new TrueBimLogPaths());
            logger.Error("Failed to register Family Manager dockable pane.", exception);
        }
    }
}
