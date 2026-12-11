using TrueBIM.App.UI;

namespace TrueBIM.App;

public sealed record TrueBimRibbonPulldownItemDefinition(
    string Name,
    string Text,
    string CommandClassName,
    TrueBimIcon Icon,
    string Tooltip,
    bool BeginsGroup = false,
    string AvailabilityClassName = "",
    string LongDescription = "");
