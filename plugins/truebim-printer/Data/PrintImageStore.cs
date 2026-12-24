using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;

namespace MaxToolsPrint.Revit
{
    internal static class PrintImageStore
    {
        internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MaxToolsPrint","SheetPreview","v1");
        internal static string Hash(string value){
            using(var h=SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");
        }
        internal static string FileFor(string revision,string sheet){
            return Path.Combine(Root,Hash(revision+"|"+PrintJobRules.PreviewPixels+"|"+sheet)+".png");
        }
        internal static void CopyAtomic(string from,string to){
            var temp=to+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                if(File.Exists(to))return;
                File.Copy(from,temp);
                File.SetLastWriteTimeUtc(temp,DateTime.UtcNow);
                File.Move(temp,to);
            }finally{try{File.Delete(temp);}catch(IOException){}}
        }
        internal static void Trim(string root,long limit){
            if(!Directory.Exists(root))return;
            long total=0;
            foreach(var f in new DirectoryInfo(root).GetFiles("*.png").OrderByDescending(x=>x.LastWriteTimeUtc)){
                try{
                    if(f.LastWriteTimeUtc<DateTime.UtcNow.AddDays(-30)||total+f.Length>limit)f.Delete();
                    else total+=f.Length;
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
