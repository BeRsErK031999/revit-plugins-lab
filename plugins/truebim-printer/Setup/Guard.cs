using System;
using System.Diagnostics;
using System.Management;
using System.IO;
using System.Security.Principal;
internal static class Guard {
    internal static void Check(string year,string root,string old){
        string sid;
        using(var user=WindowsIdentity.GetCurrent())sid=user.User.Value;
        int session;
        using(var self=Process.GetCurrentProcess())session=self.SessionId;
        foreach(var p in Process.GetProcessesByName("Revit"))using(p){
            string owner=null,path=null,version=null;
            int? other=null;
            try{other=p.SessionId;}catch(InvalidOperationException){continue;}catch(System.ComponentModel.Win32Exception){}
            try{
                using(var info=new ManagementObject("Win32_Process.Handle=\""+p.Id+"\"")){
                    info.Get();
                    other=Convert.ToInt32(info["SessionId"]);
                    path=info["ExecutablePath"] as string;
                    using(var result=info.InvokeMethod("GetOwnerSid",null,(InvokeMethodOptions)null)){
                        if(Convert.ToUInt32(result["ReturnValue"])==0)owner=result["Sid"] as string;
                    }
                }
            }catch(Exception ex){Debug.WriteLine(ex.Message);}
            if(!InstallScope.Blocks(sid,owner,session,other,year,null))continue;
            try{
                if(string.IsNullOrEmpty(path))path=p.MainModule.FileName;
                int major=FileVersionInfo.GetVersionInfo(path).FileMajorPart;
                if(major>=20&&major<=99)version=(2000+major).ToString();
            }catch(Exception ex){Debug.WriteLine(ex.Message);}
            try{if(p.HasExited)continue;}catch(System.ComponentModel.Win32Exception){}
            if(InstallScope.Blocks(sid,owner,session,other,year,version))
                throw new InvalidOperationException("Закройте Revit "+(version??"неопределённой версии")+" в своей учётной записи Windows. Другим пользователям закрывать Revit не нужно.");
        }
        if(string.IsNullOrEmpty(old))return;
        var folder=new DirectoryInfo(Path.GetDirectoryName(old));
        if(!folder.Exists||folder.Parent==null||folder.Parent.FullName!=root||!Guid.TryParseExact(folder.Name,"N",out var token))return;
        foreach(var file in folder.GetFiles("*.dll"))
            using(var handle=file.Open(FileMode.Open,FileAccess.Write,FileShare.None)){}
    }
}
