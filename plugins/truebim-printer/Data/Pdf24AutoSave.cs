using System;
using System.IO;
using System.Linq;
using System.Printing;
using System.Xml.Linq;
using Microsoft.Win32;

namespace MaxToolsPrint.Revit
{
    // PDF24's printer owns PDF creation. Its documented per-user settings can
    // direct one print job to the private staging directory without changing
    // the printer or system-wide configuration.
    internal sealed class Pdf24AutoSave : IDisposable
    {
        private const string Services=@"SOFTWARE\PDF24\Services";
        private static string DirectoryName=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MaxTools.PrintDriverLocks");
        private static string Journal=>Path.Combine(DirectoryName,"pdf24-restore.xml");
        private FileStream gate;
        private XElement backup;
        private Pdf24AutoSave(){}
        private static string NormalizePort(string value)
            => (value??"").Replace(@"\\.\pipe\",@"\\?\pipe\");
        private static object Read(RegistryKey key,string name)=>key?.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        private static bool On(RegistryKey key,string name)=>Convert.ToString(Read(key,name))=="1";
        private static FileStream Lock(){
            Directory.CreateDirectory(DirectoryName);
            return new FileStream(Path.Combine(DirectoryName,"pdf24.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        }
        // Completed, cancelled and failed jobs restore the user's settings.
        // If Revit terminated unexpectedly, restore the abandoned journal
        // before any further MaxTools PDF24 job. Never overwrite another change.
        private static void Restore(XElement saved){
            var id=(string)saved.Attribute("service");
            if(string.IsNullOrEmpty(id)||id.IndexOfAny(new[]{'\\','/'})>=0)throw new IOException("Некорректная запись восстановления PDF24.");
            var view=(RegistryView)Enum.Parse(typeof(RegistryView),(string)saved.Attribute("view"));
            using(var hive=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,view))
            using(var key=hive.OpenSubKey(Services+"\\"+id,true)){
                if(key!=null){
                    foreach(var x in saved.Elements("value").Reverse()){
                        string name=(string)x.Attribute("name");
                        var kind=(RegistryValueKind)Enum.Parse(typeof(RegistryValueKind),(string)x.Attribute("kind"));
                        object requested=kind==RegistryValueKind.DWord?(object)(int)x.Attribute("after"):(string)x.Attribute("after");
                        if(!Equals(Read(key,name),requested))continue;
                        var before=x.Attribute("before");
                        if(before==null)key.DeleteValue(name,false);
                        else{
                            var originalKind=(RegistryValueKind)Enum.Parse(typeof(RegistryValueKind),(string)x.Attribute("beforeKind"));
                            key.SetValue(name,originalKind==RegistryValueKind.DWord?(object)(int)before:(string)before,originalKind);
                        }
                    }
                    key.Flush();
                }
            }
            File.Delete(Journal);
            PrintPdfStore.Log("PDF24 USER SETTINGS RESTORED service="+id);
        }
        internal static void Recover(){
            if(!File.Exists(Journal))return;
            try{using(Lock()){if(File.Exists(Journal))Restore(XElement.Load(Journal));}}
            catch(Exception ex){PrintPdfStore.Log("PDF24 RECOVERY DEFERRED "+ex.Message);}
        }
        internal static Pdf24AutoSave Begin(string printer,string path){
            var scope=new Pdf24AutoSave();
            try{
                try{scope.gate=Lock();}
                catch(IOException ex){throw new IOException("Другой сеанс использует автосохранение PDF24. Повторите после завершения печати.",ex);}
                if(File.Exists(Journal))Restore(XElement.Load(Journal));
                string port;
                using(var server=new LocalPrintServer())
                using(var queue=server.GetPrintQueue(printer)){
                    queue.Refresh();
                    port=queue.QueuePort?.Name;
                    if(queue.NumberOfJobs!=0)throw new InvalidOperationException("Очередь PDF24 уже занята; дождитесь завершения текущих заданий.");
                }
                if(string.IsNullOrEmpty(port))throw new IOException("Не удалось определить порт выбранного PDF24.");
                foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
                using(var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view))
                using(var defaults=machine.OpenSubKey(@"SOFTWARE\PDF24"))
                using(var services=machine.OpenSubKey(Services)){
                    if(services==null)continue;
                    foreach(var id in services.GetSubKeyNames())
                    using(var service=services.OpenSubKey(id)){
                        if(!string.Equals(NormalizePort(port),NormalizePort(Read(service,"Port") as string),StringComparison.OrdinalIgnoreCase))continue;
                        bool inherited=Read(service,"AutoSaveAsService")==null&&On(defaults,"AutoSaveAsService");
                        var account=Read(service,"AutoSaveUser")??Read(defaults,"AutoSaveUser");
                        if(inherited||On(service,"NoUserOverride")||On(service,"AutoSaveAsService")||On(service,"AutoSaveUseUser")||
                           (Read(service,"AutoSaveUseUser")==null&&!string.IsNullOrWhiteSpace(account as string)))
                            throw new IOException("Автосохранение PDF24 управляется администратором или другим пользователем.");
                        // Keep all mutable values in the current user's registry only.
                        using(var user=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,view))
                        using(var key=user.CreateSubKey(Services+"\\"+id)){
                            var values=new (string name,object value,RegistryValueKind kind)[]{
                                ("AutoSaveDir",Path.GetDirectoryName(path),RegistryValueKind.String),
                                ("AutoSaveFilename",Path.GetFileNameWithoutExtension(path),RegistryValueKind.String),
                                ("AutoSaveProfile","default/best",RegistryValueKind.String),
                                ("AutoSaveUseFileChooser",0,RegistryValueKind.DWord),
                                ("AutoSaveOverwriteFile",0,RegistryValueKind.DWord),
                                ("AutoSaveShowProgress",0,RegistryValueKind.DWord),
                                ("AutoSaveOpenDir",0,RegistryValueKind.DWord),
                                ("AutoSaveOpenFile",0,RegistryValueKind.DWord),
                                ("AutoSavePrint",0,RegistryValueKind.DWord),
                                ("AutoSavePrinter","",RegistryValueKind.String),
                                ("AutoSaveUseFileCmd",0,RegistryValueKind.DWord),
                                ("AutoSaveFileCmd","",RegistryValueKind.String),
                                ("LoadInCreatorIfOpen",0,RegistryValueKind.DWord),
                                ("ControlCodesEnabled",0,RegistryValueKind.DWord),
                                ("Handler","autoSave",RegistryValueKind.String)
                            };
                            var saved=new XElement("pdf24",new XAttribute("service",id),new XAttribute("view",view));
                            foreach(var v in values){
                                var x=new XElement("value",new XAttribute("name",v.name),new XAttribute("kind",v.kind),new XAttribute("after",v.value));
                                var old=Read(key,v.name);
                                if(old!=null){
                                    var oldKind=key.GetValueKind(v.name);
                                    if(oldKind!=RegistryValueKind.String&&oldKind!=RegistryValueKind.ExpandString&&oldKind!=RegistryValueKind.DWord)
                                        throw new IOException("Неизвестный тип настройки PDF24 "+v.name);
                                    x.Add(new XAttribute("beforeKind",oldKind),new XAttribute("before",old));
                                }
                                saved.Add(x);
                            }
                            // The recovery record precedes every change.
                            var temp=Journal+"."+Guid.NewGuid().ToString("N")+".tmp";
                            saved.Save(temp);File.Move(temp,Journal);
                            scope.backup=saved;
                            foreach(var v in values)key.SetValue(v.name,v.value,v.kind);
                            key.Flush();
                            foreach(var v in values)if(!Equals(Read(key,v.name),v.value))throw new IOException("PDF24 не сохранил параметр "+v.name);
                            PrintPdfStore.Log("PDF24 USER AUTOSAVE printer="+printer+" port="+port+" service="+id+" path="+path);
                            return scope;
                        }
                    }
                }
                throw new IOException("Для выбранного порта нет локальной службы PDF24.");
            }catch(Exception ex){
                scope.Dispose();
                PrintPdfStore.Log("PDF24 AUTOSAVE ERROR "+ex);
                throw;
            }
        }
        public void Dispose(){
            try{if(backup!=null){Restore(backup);backup=null;}}
            catch(Exception ex){PrintPdfStore.Log("PDF24 RECOVERY REQUIRED "+ex);throw new IOException("Не удалось восстановить настройки PDF24. Проверьте автосохранение.",ex);}
            finally{gate?.Dispose();gate=null;}
        }
    }
}
