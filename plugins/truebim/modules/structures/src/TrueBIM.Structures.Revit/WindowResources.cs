using System;

namespace TrueBIM.Structures.Revit
{
    internal static class WindowResources
    {
        // A pack URI alone cannot reliably bind to a sibling assembly in Revit's
        // load-from context. Resolve the project reference before WPF reads BAML.
        // Keep this local to the windows that need it, without AppDomain hooks.
        internal static void EnsureLoaded()
        {
            var ui = typeof(TrueBIM.Structures.UI.HelpMark).Assembly;
            if (ui.GetName().Version != typeof(WindowResources).Assembly.GetName().Version)
                throw new InvalidOperationException("Версии TrueBIM · КР и библиотеки интерфейса не совпадают. Переустановите комплект при закрытом Revit.");
        }
    }
}
