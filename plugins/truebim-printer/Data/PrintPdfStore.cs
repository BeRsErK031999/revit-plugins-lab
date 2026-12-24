using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Xml;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace MaxToolsPrint.Revit
{
    // The mapping is tied to exact PDF bytes, not the file name or sheet number.
    internal sealed class PdfUpdatePlan
    {
        public string Path;
        public string Hash;
        public int Count;
        public Dictionary<string, int> Pages;
    }

    internal static class PrintPdfStore
    {
        private static string Root { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaxToolsPrint", "Print"); } }
        private static string FolderFile { get { return Path.Combine(Root, "last-folder.txt"); } }
        private static string MapFile(string hash) { return Path.Combine(Root, "Pages", hash + ".xml"); }
        public static string LoadFolder()
        {
            try
            {
                string path = File.ReadAllText(FolderFile).Trim();
                if (Path.IsPathRooted(path) && Directory.Exists(path)) return path;
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MaxToolsPrint", "Export");
        }
        public static void RememberFolder(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                path = Path.GetFullPath(path.Trim());
                if (!Directory.Exists(path)) return;
                Directory.CreateDirectory(Root);
                File.WriteAllText(FolderFile, path);
            }
            catch { /* A preference must not block export. */ }
        }
        public static string Fingerprint(string path)
        {
            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }
        private static readonly object LogSync=new object();
        private static readonly System.Diagnostics.Stopwatch LogClock=System.Diagnostics.Stopwatch.StartNew();
        private static readonly int LogPid=System.Diagnostics.Process.GetCurrentProcess().Id;
        public static string LogPath { get; }=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MaxToolsPrint","Logs","Commands",
            "Print-"+typeof(PrintPdfStore).Assembly.GetName().Name+"-"+LogPid+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmssfff")+".log");
        public static string BuildVersion=>typeof(PrintPdfStore).Assembly.GetName().Version.ToString(3);
        public static void Log(string text)
        {
            try
            {
                lock(LogSync){
                    Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
                    File.AppendAllText(LogPath,DateTime.Now.ToString("HH:mm:ss.fff")+" | +"+LogClock.ElapsedMilliseconds+" ms | PID "+LogPid+" | T"+System.Threading.Thread.CurrentThread.ManagedThreadId+" | "+text+Environment.NewLine);
                }
            }
            catch { }
        }
        public static Dictionary<string, int> LoadMap(string hash, int count)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            try
            {
                var xml = new XmlDocument { XmlResolver = null };
                xml.Load(MapFile(hash));
                XmlElement root = xml.DocumentElement;
                if (root == null || root.Name != "MaxToolsPdf" || root.GetAttribute("hash") != hash || root.GetAttribute("count") != count.ToString()) return result;
                foreach (XmlElement entry in root.SelectNodes("Page"))
                {
                    string id = entry.GetAttribute("id");
                    int page;
                    if (string.IsNullOrWhiteSpace(id) || !int.TryParse(entry.GetAttribute("number"), out page) || page < 1 || page > count || result.ContainsKey(id) || result.ContainsValue(page))
                        return new Dictionary<string, int>(StringComparer.Ordinal);
                    result.Add(id, page);
                }
            }
            catch { result.Clear(); }
            return result;
        }
        public static bool SaveMap(string hash, int count, IDictionary<string, int> map)
        {
            string temp = null;
            try
            {
                string file = MapFile(hash);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var xml = XmlWriter.Create(temp, new XmlWriterSettings { Indent = true }))
                {
                    xml.WriteStartElement("MaxToolsPdf");
                    xml.WriteAttributeString("hash", hash);
                    xml.WriteAttributeString("count", count.ToString());
                    foreach (var item in map.OrderBy(x => x.Value))
                    {
                        xml.WriteStartElement("Page");
                        xml.WriteAttributeString("id", item.Key);
                        xml.WriteAttributeString("number", item.Value.ToString());
                        xml.WriteEndElement();
                    }
                    xml.WriteEndElement();
                }
                if (File.Exists(file)) File.Replace(temp, file, null); else File.Move(temp, file);
                return true;
            }
            catch (Exception ex) { Log("MAP SAVE FAILED " + ex.Message); return false; }
            finally { if (temp != null) try { File.Delete(temp); } catch { } }
        }
        public static int ReadCount(string path)
        {
            using (var pdf = PdfReader.Open(path, PdfDocumentOpenMode.Import))
            {
                if (pdf.SecuritySettings.IsEncrypted) throw new InvalidOperationException("Защищённые PDF не поддерживаются.");
                if (pdf.PageCount < 1) throw new InvalidOperationException("PDF не содержит страниц.");
                return pdf.PageCount;
            }
        }
        public static void CheckUpdateAllowed(string path)
        {
            using (var pdf = PdfReader.Open(path, PdfDocumentOpenMode.Import))
            {
                if (pdf.SecuritySettings.IsEncrypted || pdf.Internals.Catalog.Elements.ContainsKey("/AcroForm") || pdf.Internals.Catalog.Elements.ContainsKey("/Perms"))
                    throw new InvalidOperationException("PDF с защитой, формами или электронной подписью не поддерживается.");
            }
        }
        public static void CheckSingle(string path)
        {
            if (ReadCount(path) != 1) throw new InvalidOperationException("Для одного листа Revit должен создать ровно одну страницу PDF.");
        }
        public static void Combine(IList<string> files, string output)
        {
            var sources = new List<PdfDocument>();
            try
            {
                int expectedPages=0;
                using (var result = new PdfDocument())
                {
                    foreach (string file in files)
                    {
                        var source = PdfReader.Open(file, PdfDocumentOpenMode.Import);
                        sources.Add(source);
                        if (source.PageCount < 1 || source.SecuritySettings.IsEncrypted) throw new InvalidOperationException("Некорректный PDF отдельного листа.");
                        expectedPages+=source.PageCount;
                        for(int page=0;page<source.PageCount;page++)result.AddPage(source.Pages[page]);
                    }
                    result.Save(output);
                }
                if (ReadCount(output) != expectedPages) throw new IOException("Количество страниц объединённого PDF не совпадает с количеством исходных страниц.");
            }
            finally { foreach (var source in sources) source.Dispose(); }
        }
        public static void ReplacePages(string sourcePath, string output, int count, IDictionary<int, string> replacements)
        {
            var opened = new List<PdfDocument>();
            try
            {
                using (var target = PdfReader.Open(sourcePath, PdfDocumentOpenMode.Modify))
                {
                    if (target.SecuritySettings.IsEncrypted || target.PageCount != count) throw new InvalidOperationException("PDF изменился или защищён.");
                    // Forms (including signatures) and certified PDFs must not be modified here.
                    if (target.Internals.Catalog.Elements.ContainsKey("/AcroForm") || target.Internals.Catalog.Elements.ContainsKey("/Perms"))
                        throw new InvalidOperationException("PDF с формами или электронной подписью не поддерживается.");
                    foreach (var replacement in replacements.OrderBy(x => x.Key))
                    {
                        if (replacement.Key < 1 || replacement.Key > count) throw new InvalidOperationException("Номер страницы за пределами PDF.");
                        var pdf = PdfReader.Open(replacement.Value, PdfDocumentOpenMode.Import);
                        opened.Add(pdf);
                        if (pdf.PageCount != 1 || pdf.SecuritySettings.IsEncrypted) throw new InvalidOperationException("Неверное количество новых страниц.");
                        // Insert before removing, so a one-page document is also supported.
                        target.InsertPage(replacement.Key - 1, pdf.Pages[0]);
                        target.Pages.RemoveAt(replacement.Key);
                    }
                    if (target.PageCount != count) throw new IOException("Количество страниц изменилось.");
                    target.Save(output);
                }
                if (ReadCount(output) != count) throw new IOException("Проверка итогового PDF не пройдена.");
            }
            finally { foreach (var pdf in opened) pdf.Dispose(); }
        }
    }

}
