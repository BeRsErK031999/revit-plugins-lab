using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Collections.Generic;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Drawing;

namespace TrueBIM.Structures.Pdf
{
    internal static class PdfUpdate
    {
        internal static int[] Targets(string text,int total,int incoming)
        {
            var fields=(text??"").Split(new[]{',',';',' ','\r','\n','\t'},StringSplitOptions.RemoveEmptyEntries);
            var indices=new List<int>();
            foreach(string field in fields)
            {
                int n;
                if(!int.TryParse(field,out n) || n<1 || n>total)
                    throw new InvalidDataException("Укажите номера от 1 до "+total+".");
                indices.Add(n-1);
            }
            if(indices.Distinct().Count()!=indices.Count) throw new InvalidDataException("Номера страниц повторяются.");
            if(indices.Count!=incoming) throw new InvalidDataException("Укажите по одному номеру на каждую новую страницу. Всего "+incoming+".");
            return indices.ToArray();
        }

        static string Hash(Stream stream)
        {
            using(var sha=SHA256.Create())
            {
                var value=Convert.ToBase64String(sha.ComputeHash(stream));
                stream.Position=0;
                return value;
            }
        }

        public static string Compose(string original,string updates,string mapping,string destination,
                                     string expected,out string verified)
        {
            verified=null;
            if(string.Equals(Path.GetFullPath(original),Path.GetFullPath(updates),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Выберите два разных файла.");
            // Read the same locked streams for validation and import. Length and
            // last-write time alone cannot identify a changed page or a replaced PDF.
            using(var source=File.Open(original,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var replacement=File.Open(updates,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                string stamp=Hash(source)+"|"+Hash(replacement)+"|"+mapping;
                if(destination!=null && expected!=stamp)
                    throw new IOException("Файлы или номера страниц изменились. Повторите проверку.");
                var summary=ComposeLocked(source,replacement,mapping,destination);
                verified=stamp;
                return summary;
            }
        }

        static string ComposeLocked(Stream source,Stream updates,string mapping,string destination)
        {
            using(var src=PdfReader.Open(source,PdfDocumentOpenMode.Import))
            using(var patch=PdfReader.Open(updates,PdfDocumentOpenMode.Import))
            {
                var positions=Targets(mapping,src.PageCount,patch.PageCount);
                if(destination==null)return "Всего страниц  "+src.PageCount+"     •     Замена  "+positions.Length+"\n"+
                    string.Join("\n",positions.Select((pos,i)=>string.Format("Стр. {0}   ←   новая стр. {1}     ·     {2:0} × {3:0} мм",
                        pos+1,i+1,patch.Pages[i].Width.Millimeter,patch.Pages[i].Height.Millimeter)));
                if(File.Exists(destination))throw new IOException("Выберите новое имя. Существующий файл сохранён.");
                var index=positions.Select((position,i)=>new {position,i}).ToDictionary(p=>p.position,p=>p.i);
                string temp=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination)),Guid.NewGuid().ToString("N")+".tmp");
                using(var output=new PdfDocument())
                {
                    for(int i=0;i<src.PageCount;i++)
                    {
                        int j;
                        output.AddPage(index.TryGetValue(i,out j)?patch.Pages[j]:src.Pages[i]);
                    }
                    try
                    {
                        using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))output.Save(file,false);
                        using(var check=PdfReader.Open(temp,PdfDocumentOpenMode.Import))
                            if(check.PageCount!=src.PageCount)throw new IOException("Число страниц не совпало.");
                        File.Move(temp,destination);
                    }
                    finally { if(File.Exists(temp))File.Delete(temp); }
                }
                return destination;
            }
        }

        internal static int Verify()
        {
            string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"check-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string a=Path.Combine(root,"a.pdf"),b=Path.Combine(root,"b.pdf"),result=Path.Combine(root,"result.pdf");
            try
            {
                foreach(string name in new[]{a,b})using(var doc=new PdfDocument())
                {
                    for(int i=0;i<(name==a?3:2);i++)
                        doc.AddPage().Width=XUnit.FromPoint((name==a?400:600)+i);
                    doc.Save(name);
                }
                string stamp,ignored;
                string original=Convert.ToBase64String(File.ReadAllBytes(a));
                string patch=Convert.ToBase64String(File.ReadAllBytes(b));
                var preview=Compose(a,b,"3,1",null,null,out stamp);
                if(string.IsNullOrEmpty(stamp)||!preview.Contains("Стр. 3")||File.Exists(result))throw new Exception("Preview");
                try { Compose(a,b,"1,3",result,stamp,out ignored);throw new Exception("Changed mapping accepted"); }
                catch(IOException){}
                var time=File.GetLastWriteTimeUtc(b);
                var bytes=File.ReadAllBytes(b);
                bytes[bytes.Length/2]^=1;
                File.WriteAllBytes(b,bytes);
                File.SetLastWriteTimeUtc(b,time);
                try { Compose(a,b,"3,1",result,stamp,out ignored);throw new Exception("Stale PDF accepted"); }
                catch(IOException e){if(!e.Message.Contains("изменились"))throw;}
                File.WriteAllBytes(b,Convert.FromBase64String(patch));
                if(File.Exists(result))throw new Exception("Rejected edit wrote a file");
                Compose(a,b,"3,1",result,stamp,out ignored);
                using(var doc=PdfReader.Open(result,PdfDocumentOpenMode.Import))
                    if(doc.PageCount!=3 || doc.Pages[0].Width.Point!=601 || doc.Pages[1].Width.Point!=401 ||
                       doc.Pages[2].Width.Point!=600)throw new Exception("Page order");
                foreach(var test in new[]{"0,1","3,3","1","1,4"})
                {
                    try { Targets(test,3,2);throw new Exception("Accepted "+test); }
                    catch(InvalidDataException){}
                }
                if(!Targets("3\t1",3,2).SequenceEqual(new[]{2,0}))throw new Exception("Tab separator");
                try { Compose(a,b,"3,1",a,stamp,out ignored);throw new Exception("Overwrote original"); }
                catch(IOException){}
                try { Compose(a,a,"3,1",null,null,out ignored);throw new Exception("Same source"); }
                catch(InvalidDataException){}
                if(original!=Convert.ToBase64String(File.ReadAllBytes(a)) ||
                   patch!=Convert.ToBase64String(File.ReadAllBytes(b)))throw new Exception("Input changed");
                return 0;
            }
            finally
            {
                foreach(var file in new[]{a,b,result})if(File.Exists(file))File.Delete(file);
                Directory.Delete(root);
            }
        }
    }
}
