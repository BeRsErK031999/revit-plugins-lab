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
    private bool krEnabled;
    private void OnSectionIdle(object? sender, IdlingEventArgs args) => syncSection?.Invoke();
    private static readonly RibbonTabLogo TabLogo = new(TabName);

    public Result OnStartup(UIControlledApplication application)
    {
        NetFrameworkAssemblyResolver.Register();
        application.ViewActivated += OnViewActivated;
        var selection = SectionSelection.Read();
        var panels = RibbonGroups.VisiblePanels(selection).ToArray();
        krEnabled = selection.Includes(TrueBimRibbon.KrPanelName);
#if TRUEBIM_STRUCTURES
        if (krEnabled && panels.SelectMany(p => p.Buttons).Any(b => b.Name == "TrueBIM_StructuresMenu"))
            StructuresRuntime.Start(application);
#endif
        foreach (string tab in new[] { TabName, TrueBimRibbon.BimTabName })
        {
            try { application.CreateRibbonTab(tab); }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { } // Another add-in may own this tab.
        }

        var shortcuts = RibbonSections.Shortcuts(panels).ToArray();
        var selector = shortcuts.Length == 0 ? null : (ComboBox)application.CreateRibbonPanel(TabName, "Раздел")
            .AddItem(new ComboBoxData("TrueBIM_ActiveSection"));
        var sections = new Dictionary<string, RibbonPanel>();
        RibbonItem? menu = null;
        RibbonItem? structures = null;
        foreach (TrueBimRibbonPanelDefinition definition in panels.Concat(shortcuts))
        {
            var tab = RibbonSections.IsBimPanel(definition.Name) ? TrueBimRibbon.BimTabName : TabName;
            RibbonPanel panel = application.CreateRibbonPanel(tab, definition.Name);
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

        if (selector != null)
        {
            syncSection = RibbonSections.Bind(selector, sections, menu, structures);
            application.Idling += OnSectionIdle;
        }
        RegisterFamilyManagerPane(application);
        // Revit can still replace the tab headers during startup, including on the home screen.
        application.Idling += OnFirstIdle;
        activity.Start(application);
#if TRUEBIM_SLAB_OPENINGS
        if (krEnabled) Modules.SlabReinforcement.SlabDialogSession.Start(application.ControlledApplication);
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
        if (krEnabled) Modules.SlabReinforcement.SlabDialogSession.Stop(application.ControlledApplication);
#endif
#if TRUEBIM_STRUCTURES
        if (krEnabled) StructuresRuntime.Stop(application);
#endif
        activity.Stop(application);
        Commands.SumParametersCommand.Shutdown();
        application.Idling -= OnSectionIdle;
        syncSection = null;
        SelectionBoxRequest.CancelPending();
        application.ViewActivated -= OnViewActivated;
        TabLogo.Detach();
        if (krEnabled) ScheduleActiveViewTracker.Clear();
        NetFrameworkAssemblyResolver.Unregister();

        return Result.Succeeded;
    }

    private void OnViewActivated(object? sender, ViewActivatedEventArgs args)
    {
        TabLogo.EnsureVisible();
        try
        {
            if (krEnabled) ScheduleActiveViewTracker.CaptureActivatedView(args.CurrentActiveView);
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
                command.ToolTip = button.Tooltip + "\nF1 — методичка по команде.";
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
