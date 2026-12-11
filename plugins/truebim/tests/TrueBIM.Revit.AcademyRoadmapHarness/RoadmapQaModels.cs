using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

internal static class RoadmapQaModels
{
    private static readonly Dictionary<string, string> workingPaths =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    internal static UIDocument Open(UIApplication ui, string input)
    {
        input = Path.GetFullPath(input);
        var fixtureRoots = new[] { RoadmapQaRun.Structure, RoadmapQaRun.Documentation };
        if (!fixtureRoots.Any(root => input.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)) || !string.Equals(Path.GetExtension(input), ".rvt",
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected QA model path.");

        if (!workingPaths.TryGetValue(input, out string target))
        {
            if (ui.Application.Documents.Cast<Document>().Any(doc =>
                    string.Equals(doc.PathName, input, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Close the previously opened fixture before running this case.");
            target = Path.Combine(Path.GetDirectoryName(input), "QA-working-" + Guid.NewGuid().ToString("N") + ".rvt");
            using (var info = BasicFileInfo.Extract(input))
            {
                if (info.IsWorkshared)
                    SaveDetachedCopy(ui, input, target);
                else
                    File.Copy(input, target, false);
            }
            workingPaths.Add(input, target);
        }

        var active = ui.ActiveUIDocument;
        if (active == null || !string.Equals(active.Document.PathName, target, StringComparison.OrdinalIgnoreCase))
            active = ui.OpenAndActivateDocument(target);
        if (active.Document.IsWorkshared || active.Document.IsReadOnly ||
            !string.Equals(active.Document.PathName, target, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected active QA project: " + active.Document.PathName);
        return active;
    }

    private static void SaveDetachedCopy(UIApplication ui, string input, string target)
    {
        using (var options = new OpenOptions { DetachFromCentralOption = DetachFromCentralOption.DetachAndDiscardWorksets })
        {
            var scratch = ui.Application.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(input), options);
            try
            {
                if (scratch.IsWorkshared)
                    throw new InvalidOperationException("The detached QA copy retained worksharing.");
                using (var save = new SaveAsOptions { OverwriteExistingFile = false, MaximumBackups = 1 })
                    scratch.SaveAs(target, save);
            }
            finally { scratch.Close(false); }
        }
    }
}
