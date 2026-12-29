using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace TrueBIM.Structures.Revit.IsoFields
{
    // Never edit a linked file in place: older RVT versions and Undo must
    // continue to resolve their own geometry. Reuse an identical revision.
    internal sealed class GripCopies : IDisposable
    {
        private readonly List<string> created = new();
        public bool Keep;
        private static string Digest(Stream stream)
        {
            stream.Position = 0;
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        public void Prepare(CadSet set, string project, int pick, bool preview)
        {
            if (pick >= 0) { set.Copies.Remove(pick); return; }
            set.Copies.Clear();
            if (set.Edits.Count == 0) return;
            if (!preview && !Path.IsPathRooted(project))
                throw new InvalidDataException("Сначала сохраните проект на диске для размещения копий DXF.");
            foreach (var group in set.Edits.GroupBy(e => e.File))
            {
                int i = group.Key;
                var drawing = GripDrawing.Open(set.Files[i], set.Unit);
                using var buffer = new MemoryStream();
                drawing.Write(buffer, group.ToArray());
                string hash = Digest(buffer);
                string file = preview ? Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".dxf") :
                    Path.Combine(Path.GetDirectoryName(project), "TrueBIM-CAD", "Map-" +
                        set.Id.ToString("N") + "-" + i + "-" + hash.Substring(0, 20) + ".dxf");
                if (!File.Exists(file))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    created.Add(file);
                    buffer.WriteTo(output);
                }
                else
                {
                    using var existing = File.OpenRead(file);
                    if (Digest(existing) != hash)
                        throw new IOException("Копия DXF была изменена. Проверьте файл " + file);
                }
                set.Copies[i] = file;
            }
        }

        public void Dispose()
        {
            if (Keep) return;
            foreach (var path in created)
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}