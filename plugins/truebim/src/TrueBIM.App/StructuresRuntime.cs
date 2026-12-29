#if TRUEBIM_STRUCTURES
using System.Reflection;
using Autodesk.Revit.UI;
using TrueBIM.App.Services.Logging;

namespace TrueBIM.App;

// Build paths, type names and API references are also verified in the final payload.
internal static class StructuresRuntime
{
    internal const string Namespace = "TrueBIM.Structures.Revit.";
    internal static string Path { get; private set; } = "";
    private static Assembly? module;
    private static Action<UIControlledApplication>? shutdown;
    internal static bool Ready => module != null;

    internal static void Start(UIControlledApplication host)
    {
        try
        {
            var main = typeof(App).Assembly;
            var root = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(main.Location)!, "Modules", "Structures");
            string year = host.ControlledApplication.VersionNumber;
            var version = main.GetName().Version;
            foreach (var part in new[] { "Core.dll", "Slabs.dll", "UI.dll", "Revit" + year + ".dll", "Pdf.exe" })
            {
                string file = "TrueBIM.Structures." + part;
                var name = AssemblyName.GetAssemblyName(System.IO.Path.Combine(root, file));
                if (name.Version != version || name.Name != System.IO.Path.GetFileNameWithoutExtension(file))
                    throw new InvalidOperationException("Проверьте версию " + file);
            }
            Path = System.IO.Path.Combine(root, "TrueBIM.Structures.Revit" + year + ".dll");
            var loaded = Assembly.LoadFrom(Path);
            var app = loaded.GetType(Namespace + "App", true)!;
            var start = (Action<UIControlledApplication>)Delegate.CreateDelegate(typeof(Action<UIControlledApplication>), app, "Start");
            shutdown = (Action<UIControlledApplication>)Delegate.CreateDelegate(typeof(Action<UIControlledApplication>), app, "Stop");
            start(host);
            module = loaded;
        }
        catch (Exception ex)
        {
            new FileTrueBimLogger(new TrueBimLogPaths()).Error("Не удалось запустить модуль КР.", ex);
        }
    }

    internal static void Stop(UIControlledApplication host)
    {
        try { shutdown?.Invoke(host); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError(ex.Message); }
        finally { shutdown = null; module = null; }
    }

#if REVIT2024_OR_GREATER
    internal static Result Openings(Autodesk.Revit.DB.Floor floor, ExternalCommandData data,
        ref string message, Autodesk.Revit.DB.ElementSet elements)
    {
        var type = module!.GetType(Namespace + "OpeningReview.SlabOpeningsCommand", true)!;
        var command = (IExternalCommand)Activator.CreateInstance(type)!;
        type.GetProperty("SelectedFloor")!.SetValue(command, floor);
        type.GetProperty("OpeningInputs")?.SetValue(command,
            Modules.SlabReinforcement.SlabDialogSession.For(floor.Document).Opening);
        return command.Execute(data, ref message, elements);
    }
#endif
}
#endif
