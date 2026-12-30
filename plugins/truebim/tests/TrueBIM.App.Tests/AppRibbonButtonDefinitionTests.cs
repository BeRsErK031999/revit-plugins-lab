using TrueBIM.App.Commands;
using TrueBIM.App.UI;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class AppRibbonButtonDefinitionTests
{
    public static TheoryData<string, string, string, string, TrueBimIcon, string> BimToolButtons { get; } = new()
    {
        {
            "TrueBIM_ColorByParameter",
            TrueBimRibbon.ModelReviewPanelName,
            "Цвета\nпо параметрам",
            $"TrueBIM.App.Commands.{nameof(ColorByParameterCommand)}",
            TrueBimIcon.ColorByParameter,
            "раскраски"
        },
        {
            "TrueBIM_ParameterAudit",
            TrueBimRibbon.ModelReviewPanelName,
            "Проверка\nпараметров",
            $"TrueBIM.App.Commands.{nameof(ParameterAuditCommand)}",
            TrueBimIcon.Check,
            "CSV или XLSX"
        },
        {
            "TrueBIM_FinishSchedule",
            TrueBimRibbon.ArPanelName,
            "Ведомость\nотделки",
            $"TrueBIM.App.Commands.{nameof(FinishScheduleCommand)}",
            TrueBimIcon.FinishSchedule,
            "ведомости отделки"
        },
        {
            "TrueBIM_PlanAnnotations",
            TrueBimRibbon.ArPanelName,
            "Оформление планов",
            $"TrueBIM.App.Commands.{nameof(PlanAnnotationsCommand)}",
            TrueBimIcon.AutoTags,
            "кладочном плане"
        },
        {
            "TrueBIM_SketchSplit",
            TrueBimRibbon.ArPanelName,
            "Разделить контуры",
            $"TrueBIM.App.Commands.{nameof(SketchSplitCommand)}",
            TrueBimIcon.FloorFinishing,
            "участками эскиза"
        },
        {
            "TrueBIM_IsoFieldRebar",
            TrueBimRibbon.KrPanelName,
            "Армирование\nпо изополям",
            $"TrueBIM.App.Commands.{nameof(IsoFieldRebarCommand)}",
            TrueBimIcon.IsoFieldRebar,
            "изополей"
        },
        {
            "TrueBIM_Lintels",
            TrueBimRibbon.KrPanelName,
            "Перемычки",
            $"TrueBIM.App.Commands.{nameof(LintelsCommand)}",
            TrueBimIcon.Lintels,
            "оформления перемычек"
        },
        {
            "TrueBIM_ScheduleImport",
            TrueBimRibbon.BimDocumentationPanelName,
            "Импорт\nтаблиц",
            $"TrueBIM.App.Commands.{nameof(ScheduleImportCommand)}",
            TrueBimIcon.ScheduleImport,
            "таблиц"
        },
        {
            "TrueBIM_RevisionClouds",
            TrueBimRibbon.BimDocumentationPanelName,
            "Пометочные облака",
            $"TrueBIM.App.Commands.{nameof(RevisionCloudsCommand)}",
            TrueBimIcon.SheetNumbering,
            "облака"
        },
        {
            "TrueBIM_ScheduleRegister",
            TrueBimRibbon.BimDocumentationPanelName,
            "Ведомость\nспецификаций",
            $"TrueBIM.App.Commands.{nameof(ScheduleRegisterCommand)}",
            TrueBimIcon.ScheduleRegister,
            "галочками"
        },
        {
            "TrueBIM_JoinCut",
            TrueBimRibbon.GeometryPanelName,
            "Соединить /\nВырезать",
            $"TrueBIM.App.Commands.{nameof(JoinCutCommand)}",
            TrueBimIcon.JoinCut,
            "геометрии"
        },
        {
            "TrueBIM_CopyParameters",
            TrueBimRibbon.ParametersPanelName,
            "Копирование\nпараметров",
            $"TrueBIM.App.Commands.{nameof(CopyParametersCommand)}",
            TrueBimIcon.CopyParameters,
            "копирования"
        },
        {
            "TrueBIM_ParaManager",
            TrueBimRibbon.ParametersPanelName,
            "ParaManager",
            $"TrueBIM.App.Commands.{nameof(ParaManagerCommand)}",
            TrueBimIcon.Parameters,
            "shared parameters"
        },
        {
            "TrueBIM_CreateWorksets",
            TrueBimRibbon.AdministrationPanelName,
            "Рабочие\nнаборы",
            $"TrueBIM.App.Commands.{nameof(CreateWorksetsCommand)}",
            TrueBimIcon.Worksets,
            "рабочих наборов"
        },
        {
            "TrueBIM_DatumExtents",
            TrueBimRibbon.BimViewsPanelName,
            "Оси\n2D/3D",
            $"TrueBIM.App.Commands.{nameof(DatumExtentCommand)}",
            TrueBimIcon.DatumExtents,
            "режимами"
        },
        {
            "TrueBIM_OpeningViews",
            TrueBimRibbon.BimViewsPanelName,
            "Фасады\nпроёмов",
            $"TrueBIM.App.Commands.{nameof(OpeningViewsCommand)}",
            TrueBimIcon.OpeningViews,
            "активном плане"
        },
        {
            "TrueBIM_BatchLinks",
            TrueBimRibbon.BimCoordinationPanelName,
            "Пакетные связи RVT",
            $"TrueBIM.App.Commands.{nameof(BatchLinksCommand)}",
            TrueBimIcon.Import,
            "моделей RVT"
        },
        {
            "TrueBIM_LinkedElementId",
            TrueBimRibbon.BimCoordinationPanelName,
            "ID элемента из связи",
            $"TrueBIM.App.Commands.{nameof(LinkedElementIdCommand)}",
            TrueBimIcon.SelectionBox,
            "в RVT-связи"
        },
        {
            "TrueBIM_ClashReport",
            TrueBimRibbon.BimCoordinationPanelName,
            "Отчёт\nколлизий",
            $"TrueBIM.App.Commands.{nameof(ClashReportCommand)}",
            TrueBimIcon.ClashReport,
            "коллизий"
        },
        {
            "TrueBIM_SharedParameterInspector",
            TrueBimRibbon.BimCoordinationPanelName,
            "Общие\nпараметры",
            $"TrueBIM.App.Commands.{nameof(SharedParameterInspectorCommand)}",
            TrueBimIcon.SharedParameters,
            "общий параметр"
        },
        {
            "TrueBIM_FamilyManager",
            TrueBimRibbon.BimLibraryPanelName,
            "Диспетчер\nсемейств",
            $"TrueBIM.App.Commands.{nameof(FamilyManagerCommand)}",
            TrueBimIcon.FamilyManager,
            "семейств"
        }
    };

    [Fact]
    public void RibbonButtons_IncludeFamilyReplacementInCoordination()
    {
        TrueBimRibbonButtonDefinition button = Assert.Single(
            TrueBimRibbon.CommandCatalog, item => item.Name == "TrueBIM_ReplaceFamilies");
        Assert.Equal(TrueBimRibbon.BimCoordinationPanelName, button.PanelName);
        Assert.Equal($"TrueBIM.App.Commands.{nameof(ReplaceFamiliesCommand)}", button.CommandClassName);
    }

    [Fact]
    public void RibbonButtons_IncludesViewVisibilityOnViewsPanel()
    {
        TrueBimRibbonButtonDefinition button = Assert.Single(
            TrueBimRibbon.CommandCatalog,
            button => string.Equals(button.Name, "TrueBIM_ViewVisibility", StringComparison.Ordinal));

        Assert.Equal(TrueBimRibbon.BimViewsPanelName, button.PanelName);
        Assert.Equal("Видимость", button.Text);
        Assert.Equal($"TrueBIM.App.Commands.{nameof(OpenViewVisibilityCommand)}", button.CommandClassName);
        Assert.Equal(TrueBimIcon.Visibility, button.Icon);
        Assert.True(button.IsPulldown);
        Assert.Contains("видимость", button.Tooltip, StringComparison.CurrentCultureIgnoreCase);

        TrueBimRibbonPulldownItemDefinition allItem = Assert.Single(
            button.Items,
            item => string.Equals(item.Name, "TrueBIM_ViewVisibility_All", StringComparison.Ordinal));
        Assert.Equal("Все", allItem.Text);
        Assert.Equal($"TrueBIM.App.Commands.{nameof(OpenViewVisibilityCommand)}", allItem.CommandClassName);
        Assert.Contains(button.Items, item => string.Equals(item.Text, "Окна", StringComparison.Ordinal));
        Assert.Contains(button.Items, item => string.Equals(item.Text, "Стены", StringComparison.Ordinal));
        Assert.Contains(button.Items, item => string.Equals(item.Text, "Воздуховоды", StringComparison.Ordinal));
        Assert.Contains(button.Items, item => string.Equals(item.Text, "Аннотации", StringComparison.Ordinal));
    }

    [Fact]
    public void RibbonButtons_GroupsOpeningViewCreationAndAnnotation()
    {
        TrueBimRibbonButtonDefinition button = Assert.Single(
            TrueBimRibbon.CommandCatalog,
            button => string.Equals(button.Name, "TrueBIM_OpeningViews", StringComparison.Ordinal));

        Assert.True(button.IsPulldown);
        TrueBimRibbonPulldownItemDefinition createItem = Assert.Single(
            button.Items,
            item => string.Equals(item.Name, "TrueBIM_OpeningViews_Create", StringComparison.Ordinal));
        Assert.Equal("Шаги 1–2: создать фасады", createItem.Text);
        Assert.Equal($"TrueBIM.App.Commands.{nameof(OpeningViewsCommand)}", createItem.CommandClassName);

        TrueBimRibbonPulldownItemDefinition annotateItem = Assert.Single(
            button.Items,
            item => string.Equals(item.Name, "TrueBIM_OpeningViews_Annotate", StringComparison.Ordinal));
        Assert.Equal("Шаг 3: оформить активный фасад", annotateItem.Text);
        Assert.Equal($"TrueBIM.App.Commands.{nameof(OpeningViewAnnotationCommand)}", annotateItem.CommandClassName);
        Assert.Equal(
            $"TrueBIM.App.Commands.{nameof(OpeningViewAnnotationCommandAvailability)}",
            annotateItem.AvailabilityClassName);

        TrueBimRibbonPulldownItemDefinition guideItem = Assert.Single(
            button.Items,
            item => string.Equals(item.Name, "TrueBIM_OpeningViews_Guide", StringComparison.Ordinal));
        Assert.Equal("Методичка: как работать", guideItem.Text);
        Assert.Equal($"TrueBIM.App.Commands.{nameof(OpeningViewsGuideCommand)}", guideItem.CommandClassName);
        Assert.Equal(TrueBimIcon.Help, guideItem.Icon);
        Assert.True(guideItem.BeginsGroup);
        Assert.Empty(guideItem.AvailabilityClassName);
    }

    [Fact]
    public void RibbonButtons_IncludesSheetNumberingOnDocumentationPanel()
    {
        TrueBimRibbonButtonDefinition button = Assert.Single(
            TrueBimRibbon.CommandCatalog,
            button => string.Equals(button.Name, "TrueBIM_SheetNumbering", StringComparison.Ordinal));

        Assert.Equal(TrueBimRibbon.BimDocumentationPanelName, button.PanelName);
        Assert.Equal("Нумератор\nлистов", button.Text);
        Assert.Equal($"TrueBIM.App.Commands.{nameof(OpenSheetNumberingCommand)}", button.CommandClassName);
        Assert.Equal(TrueBimIcon.SheetNumbering, button.Icon);
        Assert.Contains("нумератор листов", button.Tooltip, StringComparison.CurrentCultureIgnoreCase);
    }

    [Fact]
    public void RibbonButtons_IncludesVoltageDropCalculationOnEomPanel()
    {
        TrueBimRibbonButtonDefinition button = Assert.Single(
            TrueBimRibbon.CommandCatalog,
            button => string.Equals(button.Name, "TrueBIM_VoltageDropCalculation", StringComparison.Ordinal));

        Assert.Equal(TrueBimRibbon.EomPanelName, button.PanelName);
        Assert.Equal("Расчет\nпотери\nнапряжения", button.Text);
        Assert.Equal($"TrueBIM.App.Commands.{nameof(OpenVoltageDropCalculationCommand)}", button.CommandClassName);
        Assert.Equal(TrueBimIcon.VoltageDrop, button.Icon);
        Assert.Contains("потери напряжения", button.Tooltip, StringComparison.CurrentCultureIgnoreCase);
    }

    [Fact]
    public void RibbonButtons_IncludesQuickLogAccessOnHelpPanel()
    {
        TrueBimRibbonButtonDefinition button = Assert.Single(
            TrueBimRibbon.CommandCatalog,
            button => string.Equals(button.Name, "TrueBIM_OpenLogs", StringComparison.Ordinal));

        Assert.Equal(TrueBimRibbon.HelpPanelName, button.PanelName);
        Assert.Equal("Логи", button.Text);
        Assert.Equal($"TrueBIM.App.Commands.{nameof(OpenTrueBimLogsCommand)}", button.CommandClassName);
        Assert.Equal(TrueBimIcon.Logs, button.Icon);
        Assert.Contains("логов", button.Tooltip, StringComparison.CurrentCultureIgnoreCase);
    }

    [Fact]
    public void RibbonButtons_IncludeSingleUnifiedPrintButton()
    {
        TrueBimRibbonButtonDefinition printButton = Assert.Single(
            TrueBimRibbon.CommandCatalog,
            button => string.Equals(button.Name, "TrueBIM_Print", StringComparison.Ordinal));

        Assert.Equal(TrueBimRibbon.BimDocumentationPanelName, printButton.PanelName);
        Assert.Equal("Печать", printButton.Text);
        Assert.Equal($"TrueBIM.App.Commands.{nameof(OpenPrintCommand)}", printButton.CommandClassName);
        Assert.Equal(TrueBimIcon.Print, printButton.Icon);
        Assert.Contains("PDF", printButton.Tooltip, StringComparison.Ordinal);
        Assert.Contains("DWG", printButton.Tooltip, StringComparison.Ordinal);
        Assert.DoesNotContain(TrueBimRibbon.CommandCatalog, button =>
            string.Equals(button.Name, "TrueBIM_PrintPdf", StringComparison.Ordinal)
            || string.Equals(button.Name, "TrueBIM_PrintDwg", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(BimToolButtons))]
    public void RibbonButtons_IncludeBimToolScaffoldButtons(
        string name,
        string panelName,
        string text,
        string commandClassName,
        TrueBimIcon icon,
        string tooltipFragment)
    {
        TrueBimRibbonButtonDefinition button = Assert.Single(
            TrueBimRibbon.CommandCatalog,
            button => string.Equals(button.Name, name, StringComparison.Ordinal));

        Assert.Equal(panelName, button.PanelName);
        Assert.Equal(text, button.Text);
        Assert.Equal(commandClassName, button.CommandClassName);
        Assert.Equal(icon, button.Icon);
        Assert.Contains(tooltipFragment, button.Tooltip, StringComparison.CurrentCultureIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(button.LongDescription));
    }

    [Fact]
    public void RibbonPanelNames_UseReviewedOrder()
    {
        string[] expectedPanelNames =
        [
            TrueBimRibbon.QuickAccessPanelName,
            TrueBimRibbon.BimViewsPanelName,
            TrueBimRibbon.ToolsPanelName,
            TrueBimRibbon.DisciplinesPanelName,
            TrueBimRibbon.IszhPanelName,
            TrueBimRibbon.HelpPanelName
        ];

        Assert.Equal(expectedPanelNames, TrueBimRibbon.PanelNames);
    }

    [Fact]
    public void RibbonButtons_UseKnownPanelNames()
    {
        HashSet<string> knownPanels = new(TrueBimRibbon.PanelNames, StringComparer.Ordinal);

        foreach (TrueBimRibbonButtonDefinition button in TrueBimRibbon.Buttons)
        {
            Assert.Contains(button.PanelName, knownPanels);
        }
    }

    [Fact]
    public void RibbonPanelNames_DoNotIncludePanelsWithoutButtons()
    {
        HashSet<string> usedPanels = new(
            TrueBimRibbon.Buttons.Select(button => button.PanelName),
            StringComparer.Ordinal);

        foreach (string panelName in TrueBimRibbon.PanelNames)
        {
            Assert.Contains(panelName, usedPanels);
        }
    }

    [Fact]
    public void RibbonPanels_KeepReviewedRootButtonDensity()
    {
        Dictionary<string, int> maxButtonCountByPanel = new(StringComparer.Ordinal)
        {
            [TrueBimRibbon.QuickAccessPanelName] = 3,
            [TrueBimRibbon.BimViewsPanelName] = 5,
            [TrueBimRibbon.ToolsPanelName] = 3,
            [TrueBimRibbon.DisciplinesPanelName] = 1,
            [TrueBimRibbon.IszhPanelName] = 11,
            [TrueBimRibbon.HelpPanelName] = 2
        };

        foreach (string panelName in TrueBimRibbon.PanelNames)
        {
            int buttonCount = TrueBimRibbon.Buttons.Count(button => string.Equals(button.PanelName, panelName, StringComparison.Ordinal));

            Assert.Equal(maxButtonCountByPanel[panelName], buttonCount);
        }
    }

    [Fact]
    public void CompactRibbon_PreservesEveryCommandAndItsMetadata()
    {
        foreach (TrueBimRibbonButtonDefinition command in TrueBimRibbon.CommandCatalog)
        {
            if (command.IsPulldown)
            {
                TrueBimRibbonButtonDefinition menu = Assert.Single(TrueBimRibbon.Buttons, button => button.Name == command.Name);
                Assert.Equal(command.Items, menu.Items);
                Assert.Equal(command.Tooltip, menu.Tooltip);
                Assert.Equal(command.LongDescription, menu.LongDescription);
                continue;
            }

            var root = TrueBimRibbon.Buttons.Where(button => button.Name == command.Name).ToArray();
            var children = TrueBimRibbon.Buttons.SelectMany(button => button.Items).Where(item => item.Name == command.Name).ToArray();
            Assert.Equal(1, root.Length + children.Length);
            if (children.Length == 1)
            {
                TrueBimRibbonPulldownItemDefinition item = children[0];
                Assert.Equal(command.CommandClassName, item.CommandClassName);
                Assert.Equal(command.AvailabilityClassName, item.AvailabilityClassName);
                Assert.Equal(command.Icon, item.Icon);
                Assert.Equal(command.Tooltip, item.Tooltip);
                Assert.Equal(command.LongDescription, item.LongDescription);
                Assert.DoesNotContain('\n', item.Text);
            }
            else
            {
                Assert.Equal(command with { Text = command.Text.Replace("\n", " ") }, root[0]);
            }
        }
    }

    [Fact]
    public void CompactRibbon_StacksQuickAccessViewsAndHelp()
    {
        var stacks = TrueBimRibbon.Panels.Where(panel => panel.IsStacked).ToArray();
        Assert.Equal(new[] { TrueBimRibbon.QuickAccessPanelName, TrueBimRibbon.BimViewsPanelName,
            TrueBimRibbon.IszhPanelName, TrueBimRibbon.HelpPanelName }, stacks.Select(panel => panel.Name));
        foreach (TrueBimRibbonPanelDefinition stack in stacks)
        {
            Assert.Equal(stack.Name switch
            {
                TrueBimRibbon.BimViewsPanelName => 5, TrueBimRibbon.HelpPanelName => 2,
                TrueBimRibbon.IszhPanelName => 11, _ => 3
            }, stack.Buttons.Count);
            Assert.All(stack.Buttons, button => Assert.DoesNotContain('\n', button.Text));
        }
    }

    [Fact]
    public void CurtainWallElevations_IsSeparateButtonImmediatelyAfterOpeningViews()
    {
        var panel = Assert.Single(TrueBimRibbon.Panels, p => p.Name == TrueBimRibbon.BimViewsPanelName);
        Assert.Equal(new[]
        {
            "TrueBIM_ViewVisibility",
            "TrueBIM_SelectionBox",
            "TrueBIM_DatumExtents",
            "TrueBIM_OpeningViews",
            "TrueBIM_CurtainWallElevations"
        }, panel.Buttons.Select(b => b.Name));
        Assert.True(panel.IsStacked);
        var openings = panel.Buttons[3];
        Assert.True(openings.IsPulldown);
        var curtains = Assert.Single(TrueBimRibbon.Buttons, b => b.Name == "TrueBIM_CurtainWallElevations");
        Assert.Equal("Схемы витражей", curtains.Text);
        Assert.Equal(TrueBimRibbon.BimViewsPanelName, curtains.PanelName);
        Assert.Equal($"TrueBIM.App.Commands.{nameof(CurtainWallElevationsCommand)}", curtains.CommandClassName);
        Assert.False(curtains.IsPulldown);
        Assert.Empty(curtains.Items);
    }

    [Fact]
    public void CompactRibbon_QuickAccessReusesCommandsWithUniqueIds()
    {
        var quickAccess = TrueBimRibbon.Panels.Single(panel => panel.Name == TrueBimRibbon.QuickAccessPanelName);
        Assert.Equal(new[] { "TrueBIM_ColorByParameter_QuickAccess", "TrueBIM_CopyParameters_QuickAccess", "TrueBIM_Print_QuickAccess" }, quickAccess.Buttons.Select(button => button.Name));
        foreach (TrueBimRibbonButtonDefinition button in quickAccess.Buttons)
        {
            TrueBimRibbonButtonDefinition command = Assert.Single(TrueBimRibbon.CommandCatalog, item => item.CommandClassName == button.CommandClassName);
            Assert.Equal(command.AvailabilityClassName, button.AvailabilityClassName);
            Assert.Equal(command.Icon, button.Icon);
            Assert.Equal(command.Tooltip, button.Tooltip);
            Assert.Equal(command.LongDescription, button.LongDescription);
        }
    }

    [Theory]
    [InlineData("TrueBIM_AutoTags")]
    [InlineData("TrueBIM_TitleBlockFill")]
    [InlineData("TrueBIM_ScheduleRegisterSettings")]
    public void RibbonButtons_HideDeferredDocumentationTools(string name)
    {
        Assert.DoesNotContain(
            TrueBimRibbon.Buttons,
            button => string.Equals(button.Name, name, StringComparison.Ordinal));
    }

    [Fact]
    public void RibbonButtons_HaveUniqueNames()
    {
        string[] duplicateNames = TrueBimRibbon.Buttons
            .Select(button => button.Name)
            .Concat(TrueBimRibbon.Buttons.SelectMany(button => button.Items.Select(item => item.Name)))
            .GroupBy(name => name, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();

        Assert.Empty(duplicateNames);
    }

    [Fact]
    public void RibbonPanelNames_HaveUniqueNames()
    {
        string[] duplicateNames = TrueBimRibbon.PanelNames
            .GroupBy(panelName => panelName, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();

        Assert.Empty(duplicateNames);
    }

    [Fact]
    public void RibbonButtons_HaveCommandClassNames()
    {
        foreach (TrueBimRibbonButtonDefinition button in TrueBimRibbon.Buttons)
        {
            if (!button.IsPulldown)
            {
                Assert.StartsWith("TrueBIM.App.Commands.", button.CommandClassName, StringComparison.Ordinal);
                Assert.EndsWith("Command", button.CommandClassName, StringComparison.Ordinal);
            }

            foreach (TrueBimRibbonPulldownItemDefinition item in button.Items)
            {
                Assert.StartsWith("TrueBIM.App.Commands.", item.CommandClassName, StringComparison.Ordinal);
                Assert.EndsWith("Command", item.CommandClassName, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void DatumExtents_UsesActiveViewAvailability()
    {
        TrueBimRibbonButtonDefinition button = Assert.Single(
            TrueBimRibbon.Buttons,
            button => string.Equals(button.Name, "TrueBIM_DatumExtents", StringComparison.Ordinal));

        Assert.Equal($"TrueBIM.App.Commands.{nameof(DatumExtentCommandAvailability)}", button.AvailabilityClassName);
        Assert.Contains("2D-виде", button.LongDescription, StringComparison.CurrentCultureIgnoreCase);
    }

    [Fact]
    public void OpeningViews_ExplainsFacadeWorkflowInRibbonHelp()
    {
        TrueBimRibbonButtonDefinition button = Assert.Single(
            TrueBimRibbon.Buttons,
            button => string.Equals(button.Name, "TrueBIM_OpeningViews", StringComparison.Ordinal));

        Assert.Contains("двери", button.Tooltip, StringComparison.CurrentCultureIgnoreCase);
        Assert.Contains("витражи", button.Tooltip, StringComparison.CurrentCultureIgnoreCase);
        Assert.Contains("фасадные", button.Tooltip, StringComparison.CurrentCultureIgnoreCase);
        Assert.Contains("crop box", button.LongDescription, StringComparison.CurrentCultureIgnoreCase);
        Assert.Contains("CSV-отчёт", button.LongDescription, StringComparison.CurrentCultureIgnoreCase);
    }
}
