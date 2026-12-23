using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace KR.Rebar.Setup
{
    internal sealed class Release
    {
        internal readonly string Id;
        internal readonly Version Version;
        internal Release(string id, Version version) { Id = id; Version = version; }
        internal string Label { get { return Version.ToString(3); } }
    }

    internal sealed class State
    {
        internal Release Current, Previous;
        internal bool Running;
        internal string Warning;
        internal bool Matches(State other)
        {
            return Key(Current) == Key(other.Current) && Key(Previous) == Key(other.Previous);
        }
        static string Key(Release value) { return value == null ? "" : value.Id; }
    }

    // Same manifest, ordered hashes and mutex as deploy/Manage-KRRebar.ps1.
    internal sealed class Installer
    {
        const string AppId = "33A29403-6FBC-4A92-A616-BD7C48DB46AB";
        const string ClassName = "KR.Rebar.Revit2024.App";
        const string Adapter = "KR.Rebar.Revit2024.dll";
        const string Pdf = "KR.Rebar.Pdf.exe";
        const string Marker = ".kr-rebar-release";
        static readonly string[] Names = { "KR.Rebar.Core.dll", "KR.Rebar.Slabs.dll", "KR.Rebar.UI.dll", Adapter, Pdf };
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        readonly string local, roaming, common, releases, addins, manifest, previous;
        readonly bool isolated;
        readonly Dictionary<string,byte[]> package = new Dictionary<string,byte[]>();
        internal readonly Release Offered;

        static void Require(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException(why);
        }
        internal static void Plain(string path)
        {
            try {
                Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0,
                    "Путь перенаправлен. Уточните папку у администратора.\n" + path);
            } catch (FileNotFoundException) {} catch (DirectoryNotFoundException) {}
        }
        internal static string ValidateTestRoot(string root)
        {
            var dir = new DirectoryInfo(Path.GetFullPath(root));
            Require(dir.Exists && dir.Parent != null && dir.Parent.Name == "artifacts" &&
                Regex.IsMatch(dir.Name, @"\Akr-test-[a-f0-9]{32}\z") &&
                File.Exists(Path.Combine(dir.FullName, ".kr-test-root")), "Неизвестный тестовый каталог.");
            for (var p=dir; p!=null; p=p.Parent) Plain(p.FullName);
            Plain(Path.Combine(dir.FullName, ".kr-test-root"));
            return dir.FullName;
        }
        internal Installer(string testRoot)
        {
            isolated = testRoot != null;
            if (isolated) {
                var root = ValidateTestRoot(testRoot);
                local=Path.Combine(root,"Local"); roaming=Path.Combine(root,"Roaming"); common=Path.Combine(root,"Common");
            } else {
                local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                common=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            }
            Require(local.Length>0 && roaming.Length>0 && common.Length>0, "Папки профиля Windows недоступны.");
            releases=Path.Combine(local, @"KR.Rebar\Revit2024\Releases");
            addins=Path.Combine(roaming, @"Autodesk\Revit\Addins\2024");
            manifest=Path.Combine(addins,"KR.Rebar.addin");
            previous=Path.Combine(addins,"KR.Rebar.previous");
            var sum = new StringBuilder();
            using (var stream = typeof(Installer).Assembly.GetManifestResourceStream("Payload"))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read)) {
                Require(zip.Entries.Count==Names.Length,"Неполный комплект. Получите установщик заново.");
                foreach (string name in Names) {
                    var item = zip.GetEntry(name);
                    Require(item!=null && item.Length>0 && item.Length<32000000, "Ошибка комплекта " + name);
                    using(var source=item.Open())
                    using(var dest=new MemoryStream()) {
                        source.CopyTo(dest);
                        var bytes=dest.ToArray();
                        package.Add(name,bytes);
                        sum.Append(Hash(bytes));
                    }
                }
            }
            Offered=new Release(Digest(sum),typeof(Installer).Assembly.GetName().Version);
            Require(Offered.Id==BuildInfo.ReleaseId,"Контрольная сумма комплекта неверна. Получите установщик заново.");
        }
        static string Hash(byte[] data)
        {
            using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
        }
        static string Digest(StringBuilder sum)
        {
            return "v"+Hash(Encoding.ASCII.GetBytes(sum.ToString())).ToLowerInvariant();
        }
        static void CheckTree(string root,string sub)
        {
            Plain(root);
            foreach(string part in sub.Split('\\')) { root=Path.Combine(root,part); Plain(root); }
        }
        void Folders()
        {
            CheckTree(local,@"KR.Rebar\Revit2024\Releases");
            CheckTree(roaming,@"Autodesk\Revit\Addins\2024");
            CheckTree(common,@"Autodesk\Revit\Addins\2024");
            Plain(manifest); Plain(previous);
        }
        string ManifestFor(string id)
        {
            var file=SecurityElement.Escape(Path.Combine(releases,id,Adapter));
            return string.Join("\r\n",new[]{
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>",
                "<RevitAddIns>",
                "  <AddIn Type=\"Application\">",
                "    <Name>KR.Rebar</Name>",
                "    <Assembly>"+file+"</Assembly>",
                "    <AddInId>"+AppId+"</AddInId>",
                "    <FullClassName>"+ClassName+"</FullClassName>",
                "    <VendorId>KRBR</VendorId>",
                "    <VendorDescription>KR.Rebar</VendorDescription>",
                "  </AddIn>",
                "</RevitAddIns>"
            });
        }
        Release Verify(string directory,string id)
        {
            Plain(directory);
            string marker=Path.Combine(directory,Marker);
            Plain(marker);
            Require(File.Exists(marker) && File.ReadAllText(marker)==AppId+"/"+id,
                "Не удалось подтвердить принадлежность файлов KR.Rebar.\n"+directory);
            var sum=new StringBuilder();
            Version version=null;
            foreach(string name in Names) {
                string file=Path.Combine(directory,name);
                Plain(file);
                if (name==Pdf && version<new Version(0,2,0,0) && !File.Exists(file)) continue;
                Require(File.Exists(file),"Отсутствует установленный файл.\n"+file);
                var info=AssemblyName.GetAssemblyName(file);
                if (version==null) version=info.Version;
                Require(info.Name==Path.GetFileNameWithoutExtension(name) && info.Version==version,
                    "Имя или версия библиотеки отличаются от ожидаемых.\n"+file);
                using(var fs=File.OpenRead(file))
                using(var sha=SHA256.Create()) sum.Append(BitConverter.ToString(sha.ComputeHash(fs)).Replace("-",""));
            }
            Require(Digest(sum)==id,"Установленные файлы изменены. Передайте путь администратору.\n"+directory);
            return new Release(id,version);
        }
        Release Read(string path)
        {
            Plain(path);
            if(!File.Exists(path))return null;
            var text=File.ReadAllText(path);
            var m=Regex.Match(text,@"\\(v[a-f0-9]{64})\\KR\.Rebar\.Revit2024\.dll</Assembly>");
            var id=m.Groups[1].Value;
            Require(m.Success && text==ManifestFor(id), "Файл регистрации отличается от штатного. Передайте его администратору.\n"+path);
            return Verify(Path.Combine(releases,id),id);
        }
        static bool RevitRunning()
        {
            var list=Process.GetProcessesByName("Revit");
            foreach(var p in list) p.Dispose();
            return list.Length>0;
        }
        void CheckConflicts()
        {
            foreach(var dir in new[]{addins, Path.Combine(common,@"Autodesk\Revit\Addins\2024")}) {
                if(!Directory.Exists(dir))continue;
                foreach(var path in Directory.GetFiles(dir,"*.addin")){
                    if(string.Equals(path,manifest,StringComparison.OrdinalIgnoreCase))continue;
                    Plain(path);
                    var xml=File.ReadAllText(path);
                    Require(!string.Equals(Path.GetFileName(path),"KR.Rebar.addin",StringComparison.OrdinalIgnoreCase)
                        && xml.IndexOf(AppId,StringComparison.OrdinalIgnoreCase)<0
                        && xml.IndexOf(ClassName,StringComparison.OrdinalIgnoreCase)<0,
                        "Найдена вторая регистрация KR.Rebar. Передайте путь администратору.\n"+path);
                }
            }
        }
        State Inspect()
        {
            Folders();
            CheckConflicts();
            var state=new State { Current=Read(manifest), Previous=Read(previous), Running=!isolated && RevitRunning() };
            Require(state.Current!=null || state.Previous==null,"Найдена только резервная регистрация. Обратитесь к администратору.");
            return state;
        }
        static void WriteNew(string path,byte[] data)
        {
            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                file.Write(data,0,data.Length);file.Flush(true);
            }
        }
        // Only the five owned files and our marker are candidates for removal.
        static void RemoveFiles(string dir)
        {
            Plain(dir);
            foreach(var name in Names.Concat(new[]{Marker})){
                var path=Path.Combine(dir,name);
                Plain(path);
                if(File.Exists(path))File.Delete(path);
            }
            if(!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir,false);
        }
        bool Prepare()
        {
            var dir=Path.Combine(releases,Offered.Id);
            Plain(dir);
            if(Directory.Exists(dir)){Verify(dir,Offered.Id);return false;}
            Directory.CreateDirectory(releases);
            var temp=Path.Combine(releases,".stage-"+Guid.NewGuid().ToString("N"));
            Require(!Directory.Exists(temp),"Служебный каталог уже существует.");
            Directory.CreateDirectory(temp);
            try {
                foreach(var pair in package) WriteNew(Path.Combine(temp,pair.Key),pair.Value);
                WriteNew(Path.Combine(temp,Marker),Utf8.GetBytes(AppId+"/"+Offered.Id));
                Require(Verify(temp,Offered.Id).Version==Offered.Version,"Неверная версия в комплекте.");
                Directory.Move(temp,dir);
                return true;
            } finally { if(Directory.Exists(temp))RemoveFiles(temp); }
        }
        void Recheck(State before)
        {
            var now=Inspect();
            Require(before.Matches(now),"Установка изменилась. Обновите сведения и повторите.");
            Require(!now.Running,"Закройте все окна Revit и нажмите «Проверить снова».");
        }
        void Switch(State before,Release next)
        {
            Directory.CreateDirectory(addins);
            string tmp=Path.Combine(addins,"KR.Rebar."+Guid.NewGuid().ToString("N")+".tmp");
            try {
                WriteNew(tmp,Utf8.GetBytes(ManifestFor(next.Id)));
                Recheck(before);
                Verify(Path.Combine(releases,next.Id),next.Id);
                if(before.Current==null)File.Move(tmp,manifest);
                else File.Replace(tmp,manifest,previous);
            } finally { if(File.Exists(tmp))File.Delete(tmp); }
        }
        string Retire(Release old)
        {
            if(old==null)return null;
            var path=Path.Combine(releases,old.Id);
            try { Verify(path,old.Id);RemoveFiles(path);return null; }
            catch(Exception e){return "Не удалось убрать неактивную копию. "+e.Message;}
        }
        void RemoveRegistration(State state)
        {
            Recheck(state);
            if(state.Previous==null){File.Delete(manifest);return;}
            string save=Path.Combine(addins,"KR.Rebar."+Guid.NewGuid().ToString("N")+".tmp");
            File.Move(previous,save);
            try {File.Delete(manifest);}
            catch {File.Move(save,previous);throw;}
            File.Delete(save);
        }
        void UndoStaging(State before,Release next)
        {
            // Never remove a pre-existing, active or unverified release.
            try {
                Folders();
                var now=new State {Current=Read(manifest),Previous=Read(previous)};
                if(now.Matches(before) && (now.Current==null || now.Current.Id!=next.Id)
                    && (now.Previous==null || now.Previous.Id!=next.Id))Retire(next);
            } catch(IOException) {} catch(UnauthorizedAccessException) {} catch(InvalidOperationException) {}
        }
        internal State Run(string action,State displayed)
        {
            using(var mutex = new Mutex(false,@"Local\KRRebar-"+AppId)){
                bool acquired=false;
                try {
                    try {acquired=mutex.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
                    Require(acquired,"Другая установка KR.Rebar ещё выполняется. Дождитесь её завершения.");
                    var state=Inspect();
                    if(action=="Status")return state;
                    Require(!state.Running,"Сохраните работу и закройте все окна Revit.");
                    Require(displayed!=null && displayed.Matches(state),"Состояние изменилось. Нажмите «Проверить снова».");
                    string warning=null;
                    if(action=="Uninstall"){
                        if(state.Current==null)return state;
                        RemoveRegistration(state);
                        warning=Retire(state.Current);
                        if(state.Previous!=null && state.Current.Id!=state.Previous.Id)
                            warning=Retire(state.Previous) ?? warning;
                    }else{
                        Require(action=="Install" || action=="Rollback","Неизвестная операция.");
                        var next=action=="Rollback"?state.Previous:Offered;
                        Require(next!=null,"Нет предыдущей версии для возврата.");
                        if(state.Current!=null && next.Id==state.Current.Id)return state;
                        bool staged=false;
                        if(action=="Install"){
                            Require(state.Current==null || Offered.Version>=state.Current.Version,
                                "Уже установлена более новая версия KR.Rebar.");
                            staged=Prepare();
                        }
                        try {Switch(state,next);}
                        catch {if(staged)UndoStaging(state,next);throw;}
                        var updated=Inspect();
                        Require(updated.Current!=null && updated.Current.Id==next.Id &&
                            (state.Current==null || (updated.Previous!=null && updated.Previous.Id==state.Current.Id)),
                            "Не удалось подтвердить переключение версии.");
                        if(state.Previous!=null && state.Previous.Id!=next.Id &&
                            (state.Current==null || state.Current.Id!=state.Previous.Id))warning=Retire(state.Previous);
                    }
                    var result=Inspect();
                    result.Warning=warning;
                    return result;
                } finally { if(acquired)mutex.ReleaseMutex(); }
            }
        }
    }
}
