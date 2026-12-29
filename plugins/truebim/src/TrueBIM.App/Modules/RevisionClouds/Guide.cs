#nullable disable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;

namespace TrueBIM.App.Modules.RevisionClouds
{
    internal static class Guide
    {
        internal static string Extract(string root)
        {
            var assembly = typeof(Guide).Assembly;
            string dir = Path.Combine(root, "TrueBIM", "CloudMarks", assembly.ManifestModule.ModuleVersionId.ToString("N"));
            string path = Path.Combine(dir, "Пометочные облака.pdf");
            Directory.CreateDirectory(dir);
            using (var stream = assembly.GetManifestResourceStream("CloudMarks.Guide.pdf"))
            {
                if (stream == null) throw new FileNotFoundException("В сборке отсутствует методичка.");
                using (var buffer = new MemoryStream())
                {
                    stream.CopyTo(buffer);
                    byte[] data = buffer.ToArray();
                    if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(data)) return path;
                    File.WriteAllBytes(path, data);
                }
            }
            return path;
        }

        internal static void Open(Window owner)
        {
            string path = null;
            try
            {
                path = Extract(Path.GetTempPath());
                using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { }
            }
            catch (Exception ex)
            {
                string hint = path == null ? "" : "\n\nОткройте PDF вручную\n" + path;
                MessageBox.Show(owner, "Не удалось открыть методичку. " + ex.Message + hint,
                    "Пометочные облака", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
