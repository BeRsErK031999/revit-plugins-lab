using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

internal static class RevitRestart {
    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool CloseHandle(IntPtr handle);

    private static string ReadOwner(Process p){
        // WMI can be restricted by a workstation policy. A readable process token
        // provides the same SID without requiring administrator privileges.
        try{
            IntPtr token;
            if(OpenProcessToken(p.Handle,8,out token)){
                try{using(var identity=new WindowsIdentity(token))return identity.User.Value;}
                finally{CloseHandle(token);}
            }
        }catch(Exception ex){Debug.WriteLine(ex.Message);}
        try{
            using(var info=new ManagementObject("Win32_Process.Handle=\""+p.Id+"\"")){
                using(var result=info.InvokeMethod("GetOwnerSid",null,(InvokeMethodOptions)null)){
                    if(Convert.ToUInt32(result["ReturnValue"])==0)return result["Sid"] as string;
                }
            }
        }catch(Exception ex){Debug.WriteLine(ex.Message);}
        return null;
    }

    private static string Version(string path){
        if(string.IsNullOrWhiteSpace(path))return null;
        try{
            if(!string.Equals(Path.GetFileName(path),"Revit.exe",StringComparison.OrdinalIgnoreCase))return null;
            int major=FileVersionInfo.GetVersionInfo(path).FileMajorPart;
            if(major>=20&&major<=99)return (2000+major).ToString();
            if(major>=2020&&major<=2099)return major.ToString();
        }catch(Exception ex){Debug.WriteLine(ex.Message);}
        return null;
    }

    private static bool Exited(Process p){
        try{return p.HasExited;}catch(InvalidOperationException){return true;}
    }

    internal static async Task Run(string year,Action<string> progress,Func<bool> cancelled){
        string sid;
        using(var user=WindowsIdentity.GetCurrent())sid=user.User.Value;
        int session;
        using(var self=Process.GetCurrentProcess())session=self.SessionId;

        var processes=Process.GetProcessesByName("Revit");
        var selected=new List<Process>();
        string exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Autodesk","Revit "+year,"Revit.exe");
        try{
            foreach(var p in processes){
                int? other=null;
                try{other=p.SessionId;}catch(InvalidOperationException){continue;}catch(System.ComponentModel.Win32Exception){}
                if(other.HasValue&&other.Value!=session)continue;
                if(Exited(p))continue;
                string owner=ReadOwner(p);
                if(!string.IsNullOrEmpty(owner)&&!string.Equals(sid,owner,StringComparison.OrdinalIgnoreCase))continue;
                string path=null;
                try{path=p.MainModule.FileName;}catch(Exception ex){Debug.WriteLine(ex.Message);}
                if(string.IsNullOrEmpty(path)){
                    try{using(var info=new ManagementObject("Win32_Process.Handle=\""+p.Id+"\"")){info.Get();path=info["ExecutablePath"] as string;}}
                    catch(Exception ex){Debug.WriteLine(ex.Message);}
                }
                if(Exited(p))continue;
                var action=RestartScope.Decide(sid,owner,session,other,year,Version(path));
                if(action==RestartAction.Ignore)continue;
                if(action!=RestartAction.Close)throw new InvalidOperationException("Не удалось безопасно определить владельца или версию открытого Revit. Модуль уже установлен.");
                if(selected.Count>0&&!string.Equals(exe,path,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Обнаружены разные пути Revit "+year+".");
                exe=path;
                selected.Add(p);
            }
            if(!File.Exists(exe)||Version(exe)!=year)
                throw new IOException("Не найден Revit.exe выбранной версии: "+exe);
            var timer=Stopwatch.StartNew();
            // The Revit save/synchronize dialogs remain visible and under user control.
            // Close one instance at a time so their dialogs cannot obscure one another.
            foreach(var p in selected){
                if(cancelled())return;
                if(Exited(p))continue;
                progress("Закрытие Revit "+year+". При необходимости подтвердите сохранение проектов.");
                p.Refresh();
                if(!p.CloseMainWindow()&&!Exited(p))
                    throw new InvalidOperationException("Revit занят или его окно недоступно.");
                while(!Exited(p)){
                    if(cancelled())return;
                    if(timer.Elapsed>=TimeSpan.FromMinutes(3))
                        throw new TimeoutException("Закрытие Revit отменено или не завершено за 3 минуты.");
                    await Task.Delay(350);
                }
            }
            if(cancelled())return;
            progress("Запуск Revit "+year+"…");
            using(var started=Process.Start(new ProcessStartInfo(exe){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(exe)})){
                if(started==null)throw new IOException("Windows не вернула процесс Revit.");
            }
        }finally{foreach(var p in processes)p.Dispose();}
    }
}
