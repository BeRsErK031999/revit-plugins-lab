using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TrueBIM.Structures.Slabs.Vertical
{
    // One project index per Windows profile. The domain never stores native
    // ElementIds, document paths or instances of Revit objects.
    public sealed class CageSet
    {
        public readonly Guid Id;
        public readonly string Name, Profile, Applied;
        public readonly IReadOnlyList<string> Hosts;

        public CageSet(Guid id, string name, IEnumerable<string> hosts, string profile, string applied)
        {
            Id = id;
            Name = (name ?? "").Trim();
            Profile = profile ?? "";
            Applied = applied ?? "";
            if (hosts == null) throw new ArgumentNullException("hosts", "Выберите состав ТЗА.");
            Hosts = Array.AsReadOnly(hosts.ToArray());
            if (Id == Guid.Empty || Name.Length == 0 || Name.Length > 72 || Name.Any(char.IsControl) ||
                Hosts.Count < 1 || Hosts.Count > 100 || Hosts.Any(h => string.IsNullOrWhiteSpace(h) ||
                h.Length > 128 || h.Any(char.IsControl)) || Hosts.Distinct().Count() != Hosts.Count ||
                Profile.Length > 300000 || Applied.Length > 128)
                throw new ArgumentException("Проверьте имя и состав ТЗА. Выберите от 1 до 100 разных элементов.");
        }
    }

    public sealed class CageRegister
    {
        const int Capacity = 100;
        const int MaxBytes = 8388608;
        readonly string file;
        readonly string project;

        public CageRegister(string directory, string projectKey)
        {
            if (string.IsNullOrWhiteSpace(projectKey)) throw new ArgumentException("Не найден ключ проекта.");
            project = Fingerprint(new[] { projectKey });
            file = Path.Combine(directory, project + ".tza");
        }

        public static string Fingerprint(IEnumerable<string> values)
        {
            var bytes = Encoding.UTF8.GetBytes(string.Join("\n", values.OrderBy(x => x, StringComparer.Ordinal)));
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        static string Encode(string value) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)); }
        static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        static string Decode(string text) { return StrictUtf8.GetString(Convert.FromBase64String(text)); }

        public static string Revision(CageSet item)
        {
            return item.Id.ToString("N") + "|" + Encode(item.Name) + "|" + Encode(item.Profile) + "|" +
                Encode(item.Applied) + "|" + string.Join(",", item.Hosts.Select(Encode));
        }

        static void Validate(IList<CageSet> sets)
        {
            if (sets.Count > Capacity) throw new InvalidDataException("Предел локального реестра — 100 групп.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<Guid>();
            var hosts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var set in sets)
            {
                if (!ids.Add(set.Id) || !names.Add(set.Name))
                    throw new InvalidDataException("Имя ТЗА уже занято. Выберите другое.");
                foreach (string h in set.Hosts)
                    if (!hosts.Add(h)) throw new InvalidDataException("В составе есть элемент другого ТЗА. Проверьте назначение.");
            }
        }

        public List<CageSet> Read()
        {
            var sets = new List<CageSet>();
            if (!File.Exists(file)) return sets;
            if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException("Превышен размер файла ТЗА.");
            string[] lines = File.ReadAllLines(file, Encoding.UTF8);
            if (lines.Length == 0 || lines[0] != "KR.Cages.1|" + project)
                throw new InvalidDataException("Файл ТЗА повреждён либо относится к другому проекту.");
            foreach (string line in lines.Skip(1))
            {
                string[] cells = line.Split('|');
                if (cells.Length != 5) throw new InvalidDataException("Не удалось прочитать состав ТЗА.");
                try
                {
                    sets.Add(new CageSet(Guid.ParseExact(cells[0], "N"), Decode(cells[1]),
                        cells[4].Split(',').Select(Decode), Decode(cells[2]), Decode(cells[3])));
                }
                catch (FormatException ex) { throw new InvalidDataException("Повреждена запись в реестре ТЗА.", ex); }
                catch (ArgumentException ex) { throw new InvalidDataException("Некорректные данные в реестре ТЗА.", ex); }
            }
            Validate(sets);
            return sets;
        }

        // Compare and swap under an exclusive lock. A stale dialog can neither
        // overwrite a newer profile nor detach somebody else's selection.
        public void Change(CageSet before, CageSet after)
        {
            if ((before == null && after == null) || (before != null && after != null && before.Id != after.Id))
                throw new ArgumentException("Проверьте идентификатор ТЗА.");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            using (File.Open(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                var sets = Read();
                if (before != null)
                {
                    int index = sets.FindIndex(s => s.Id == before.Id);
                    if (index < 0 || Revision(sets[index]) != Revision(before))
                        throw new InvalidOperationException("Состав ТЗА изменился. Откройте реестр заново.");
                    sets.RemoveAt(index);
                }
                if (after != null) sets.Add(after);
                Validate(sets);
                string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    var lines = new[] { "KR.Cages.1|" + project }.Concat(sets.OrderBy(s => s.Name).Select(Revision));
                    using (var output = new StreamWriter(temp, false, new UTF8Encoding(false)))
                        foreach (var line in lines) output.WriteLine(line);
                    if (new FileInfo(temp).Length > MaxBytes) throw new InvalidDataException("Превышен размер реестра ТЗА.");
                    if (File.Exists(file)) File.Replace(temp, file, null);
                    else File.Move(temp, file);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }
    }
}
