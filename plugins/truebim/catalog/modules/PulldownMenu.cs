using Autodesk.Revit.UI;
using TrueBIM.App;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.Catalog;

internal static class PulldownMenu
{
    internal static PulldownButton Create(
        UIControlledApplication application,
        string id,
        string label,
        TrueBimIcon icon,
        IReadOnlyList<TrueBimRibbonPulldownItemDefinition> items,
        Action<TrueBimRibbonPulldownItemDefinition, PushButton>? registerItem = null)
    {
        RibbonPanel panel = application.CreateRibbonPanel($"TrueBIM · {label}");
        PulldownButtonData menu = new($"TrueBIM_Catalog_{id}", label)
        {
            ToolTip = label,
            Image = IconFactory.CreateImage(icon, TrueBimTheme.IconSizeRibbonSmall),
            LargeImage = IconFactory.CreateImage(icon, TrueBimTheme.IconSizeRibbon)
        };
        PulldownButton pulldown = (PulldownButton)panel.AddItem(menu);
        foreach (TrueBimRibbonPulldownItemDefinition item in items)
        {
            if (item.BeginsGroup)
            {
                pulldown.AddSeparator();
            }

            PushButtonData data = new($"Catalog_{item.Name}", item.Text, typeof(PulldownMenu).Assembly.Location, item.CommandClassName)
            {
                Image = IconFactory.CreateImage(item.Icon, TrueBimTheme.IconSizeRibbonSmall),
                LargeImage = IconFactory.CreateImage(item.Icon, TrueBimTheme.IconSizeRibbon),
                ToolTip = item.Tooltip,
                LongDescription = item.LongDescription
            };
            if (!string.IsNullOrEmpty(item.AvailabilityClassName))
            {
                data.AvailabilityClassName = item.AvailabilityClassName;
            }

            PushButton button = pulldown.AddPushButton(data);
            registerItem?.Invoke(item, button);
        }

        return pulldown;
    }
}
