#if REVIT2022_OR_GREATER && NET48
#nullable disable
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace TrueBIM.App.Modules.ScheduleLists
{
    internal sealed class Preferences
    {
        public string Source, Target;
        public int Separator, Range;
        public bool ScheduleOnly;
        public static string FileName
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScheduleLists", "LastOptions.xml"); }
        }

        public static Preferences Load(string path)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length > 16384) return new Preferences();
                var xml = XElement.Load(path);
                return new Preferences {
                    Source = (string)xml.Attribute("source"), Target = (string)xml.Attribute("target"),
                    ScheduleOnly = (string)xml.Attribute("scheduleOnly") == "true",
                    Separator = Index(xml, "separator", ListFormat.Separators.Length),
                    Range = Index(xml, "range", ListFormat.Ranges.Length)
                };
            }
            catch (Exception) { return new Preferences(); }
        }

        private static int Index(XElement xml, string name, int count)
        {
            int n;
            return Int32.TryParse((string)xml.Attribute(name), out n) && n >= 0 && n < count ? n : 0;
        }

        public static Choice Find(Choice[] available, string key)
        {
            var matches = available.Where(x => x.Key == key).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                new XElement("options", new XAttribute("source", Source), new XAttribute("target", Target),
                    new XAttribute("scheduleOnly", ScheduleOnly),
                    new XAttribute("separator", Separator), new XAttribute("range", Range)).Save(temp);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
    }
}
#endif
