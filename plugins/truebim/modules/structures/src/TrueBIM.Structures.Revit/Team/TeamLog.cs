using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace TrueBIM.Structures.Revit.Team
{
    internal static class TeamLog
    {
        private const int TailSize = 128 * 1024;

        internal static string ReadTail(string path)
        {
            const string empty = "Пока нет записей.";
            try
            {
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    // Freeze the read boundary even if another instance is appending records.
                    long length = input.Length;
                    int count = (int)Math.Min(length, TailSize + 1);
                    var bytes = new byte[count];
                    input.Seek(length - count, SeekOrigin.Begin);
                    int used = 0;
                    while (used < count)
                    {
                        int n = input.Read(bytes, used, count - used);
                        if (n == 0) break;
                        used += n;
                    }
                    int start = 0;
                    if (count > TailSize)
                    {
                        // The look-behind byte preserves a complete line on the exact boundary.
                        int newline = Array.IndexOf(bytes, (byte)'\n', 0, used);
                        if (newline < 0 || newline == used - 1) return "Последняя запись превышает 128 КБ.";
                        start = newline + 1;
                    }
                    else if (used >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
                        start = 3;
                    if (start >= used) return empty;
                    return Encoding.UTF8.GetString(bytes, start, used - start);
                }
            }
            catch (FileNotFoundException) { return empty; }
            catch (DirectoryNotFoundException) { return empty; }
        }

        internal static string InspectRelease(string dir, string host = "Revit2024")
        {
            try
            {
                Version version = null;
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return "пропущено перенаправление";
                foreach (var part in new[] { "Core", "Slabs", "UI", host })
                {
                    string name = "TrueBIM.Structures." + part;
                    string path = Path.Combine(dir, name + ".dll");
                    if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        return "проверьте " + name;
                    var info = AssemblyName.GetAssemblyName(path);
                    if (info.Name != name || (version != null && version != info.Version)) return "несогласованные библиотеки";
                    version = info.Version;
                }
                return "Версия " + version + "  ·  4 библиотеки";
            }
            catch (Exception ex) { return "ошибка чтения " + ex.GetType().Name; }
        }
    }
}
