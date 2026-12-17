using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Drawing;

namespace KR.Rebar.Pdf
{
    internal static class PdfUpdate
    {
        internal static int[] Targets(string text,int total,int incoming)
        {
            var fields=text.Split(new[]{',',';',' ','\r','\n'},StringSplitOptions.RemoveEmptyEntries);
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

        public static string Compose(string original,string updates,string mapping,string destination)
        {
            if(string.Equals(Path.GetFullPath(original),Path.GetFullPath(updates),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Выберите два разных файла.");
            using(var src=PdfReader.Open(original,PdfDocumentOpenMode.Import))
            using(var patch=PdfReader.Open(updates,PdfDocumentOpenMode.Import))
            {
                var positions=Targets(mapping,src.PageCount,patch.PageCount);
                var index=positions.Select((position,i)=>new {position,i}).ToDictionary(p=>p.position,p=>p.i);
                string summary="Всего страниц  "+src.PageCount+"     •     Замена  "+positions.Length+"\n"+
                    string.Join("\n",positions.Select((pos,i)=>string.Format("Стр. {0}   ←   новая стр. {1}     ·     {2:0} × {3:0} мм",
                        pos+1,i+1,patch.Pages[i].Width.Millimeter,patch.Pages[i].Height.Millimeter)));
                if(destination==null)return summary;
                if(File.Exists(destination))throw new IOException("Выберите новое имя. Существующий файл сохранён.");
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
                return summary;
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
                Compose(a,b,"3,1",result);
                using(var doc=PdfReader.Open(result,PdfDocumentOpenMode.Import))
                    if(doc.PageCount!=3 || doc.Pages[0].Width.Point!=601 || doc.Pages[1].Width.Point!=401 ||
                       doc.Pages[2].Width.Point!=600)throw new Exception("Page order");
                foreach(var test in new[]{"0,1","3,3","1","1,4"})
                {
                    try { Targets(test,3,2);throw new Exception("Accepted "+test); }
                    catch(InvalidDataException){}
                }
                try { Compose(a,b,"3,1",a);throw new Exception("Overwrote original"); }
                catch(IOException){}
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
