using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.Revit.IsoFields
{
    internal static class DxfPlan
    {
        private static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrueBIM", "Structures", "Dxf");

        // A model never supplies a path to open. Only a file selected locally
        // for this specific document, view and host can be refreshed.
        private static string Key(Floor floor, View view, SlabSnapshot slab, string settings)
        {
            var doc = floor.Document;
            var text = new StringBuilder(doc.PathName).Append('|').Append(doc.ProjectInformation.UniqueId)
                .Append('|').Append(floor.UniqueId).Append('|').Append(view.UniqueId);
            foreach (double n in new[] { slab.Origin.X, slab.Origin.Y, slab.Origin.Z, slab.Length,
                slab.Width, slab.Thickness, slab.AxisX.X, slab.AxisX.Y, slab.AxisY.X, slab.AxisY.Y,
                view.RightDirection.X, view.RightDirection.Y, view.UpDirection.X, view.UpDirection.Y })
                text.Append('|').Append(n.ToString("R", CultureInfo.InvariantCulture));
            text.Append('|').Append(settings);
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()))).Replace("-", "");
        }

        internal static IsoDxfSetup Saved(Floor floor, View view)
        {
            var field = IsoOverlay.DxfField(floor, view);
            if (field == null) return null;
            return Resolve(floor, view, SlabReader.Read(floor), field);
        }

        internal static IsoDxfSetup Resolve(Floor floor, View view, SlabSnapshot slab, string field)
        {
            if (field == null || field.Length != 129 || field[64] != '|') return null;
            for (int i = 0; i < field.Length; ++i)
                if (i != 64 && !Uri.IsHexDigit(field[i])) return null;
            var path = Path.Combine(Folder, field.Substring(0, 64) + ".xml");
            if (!File.Exists(path) || new FileInfo(path).Length > 262144) return null;
            var xml = File.ReadAllText(path, Encoding.UTF8);
            if (!field.StartsWith(Key(floor, view, slab, xml) + "|", StringComparison.Ordinal)) return null;
            var result = IsoDxfSetup.Parse(xml);
            result.Hash = field.Substring(65);
            return result;
        }

        private static string Remember(Floor floor, View view, SlabSnapshot slab, IsoDxfSetup setup)
        {
            var config = setup.Copy();
            config.Hash = null;
            string xml = config.Serialize();
            var key = Key(floor, view, slab, xml);
            Directory.CreateDirectory(Folder);
            var file = Path.Combine(Folder, key + ".xml");
            if (!File.Exists(file))
            {
                string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(tmp, xml, new UTF8Encoding(false));
                    File.Move(tmp, file);
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
            if (new FileInfo(file).Length > 262144 || !string.Equals(File.ReadAllText(file), xml, StringComparison.Ordinal))
                throw new InvalidDataException("Сохранённые настройки DXF повреждены. Выберите файл заново.");
            return key + "|" + setup.Hash;
        }

        internal sealed class Frame : IDisposable
        {
            internal readonly DxfDrawing Drawing;
            internal readonly IsoDxfSetup Setup;
            internal readonly double Angle;
            private FileStream source;
            private Timer timeout;

            internal Frame(DxfDrawing drawing, IsoDxfSetup setup, double angle, CancellationToken token)
            {
                Drawing = drawing;
                Setup = setup.Copy();
                Angle = angle;
                var input = new FileStream(setup.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                                           FileOptions.SequentialScan);
                try
                {
                    if (input.Length <= 0 || input.Length > 64L * 1024 * 1024)
                        throw new InvalidDataException("Проверьте размер DXF.");
                    using (var sha = SHA256.Create())
                    {
                        var buffer = new byte[65536];
                        int n;
                        while ((n = input.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            sha.TransformBlock(buffer, 0, n, buffer, 0);
                        }
                        sha.TransformFinalBlock(buffer, 0, 0);
                        if (!string.Equals(BitConverter.ToString(sha.Hash).Replace("-", ""), setup.Hash, StringComparison.Ordinal))
                            throw new InvalidOperationException("DXF изменился после предпросмотра. Перечитайте файл.");
                    }
                    source = input;
                    // Revit may remain inside another command. Do not retain a
                    // network file handle indefinitely waiting for the next idle.
                    timeout = new Timer(_ => { lock (this) { if (timeout != null) Dispose(); } }, null, 12000, Timeout.Infinite);
                }
                catch { input.Dispose(); throw; }
            }

            internal bool Take()
            {
                lock (this)
                {
                    if (source == null || timeout == null) return false;
                    timeout.Dispose();
                    timeout = null;
                    return true;
                }
            }

            public void Dispose()
            {
                lock (this)
                {
                    if (timeout != null) timeout.Dispose();
                    timeout = null;
                    if (source != null) source.Dispose();
                    source = null;
                }
            }
        }

        internal static Frame Prepare(SlabSnapshot slab, double angle, IsoDxfSetup setup,
                                      IsoDxfGeometry geometry, CancellationToken token)
        {
            if (setup == null || geometry == null || string.IsNullOrEmpty(setup.Hash) ||
                setup.Hash != geometry.Hash || setup.Units != geometry.Units)
                throw new InvalidOperationException("Привязка DXF устарела. Сверьте заново.");
            token.ThrowIfCancellationRequested();
            var drawing = DxfDrawing.Render(slab, angle, geometry, setup.Opacity, token);
            return new Frame(drawing, setup, angle, token);
        }

        internal static string Place(Floor floor, View view, SlabSnapshot slab,
                                     IsoDxfSetup setup, IsoDxfGeometry geometry)
        {
            using (var frame = Prepare(slab, IsoOverlay.Angle(slab, view), setup, geometry, CancellationToken.None))
                return Write(floor, view, slab, frame);
        }

        internal static string Write(Floor floor, View view, SlabSnapshot slab, Frame frame)
        {
            return Commit(floor, view, slab, frame, true);
        }

        internal static string Commit(Floor floor, View view, SlabSnapshot slab, Frame frame, bool reloadLinks)
        {
            if (frame == null || !frame.Take() || Math.Abs(IsoOverlay.Angle(slab, view) - frame.Angle) > 1e-8)
                throw new InvalidOperationException("Изменился вид или истекло время проверки файла. Обновите просмотр DXF.");
            var field = Remember(floor, view, slab, frame.Setup);
            var image = frame.Drawing;
            var message = IsoOverlay.Store(floor, view, slab, image.Bytes, image.Width, image.Height, 0, 0, field, true);
            if (reloadLinks) DxfRefresh.Invalidate();
            return message;
        }

        internal static string Remove(Floor floor, View view)
        {
            var result = IsoOverlay.Erase(floor, view, true);
            DxfRefresh.Invalidate();
            return result;
        }
    }
}
