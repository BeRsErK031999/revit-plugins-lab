using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Collections.Generic;
namespace MaxToolsPrint.Revit
{
    internal sealed class PrintPreferences
    {
        public string Printer="", Paper="", DwgSetup="";
        public string EditableFolder="";
        public bool EditableDwg=true, EditableDxf=false;
        public bool Preview=true, Color=true, Combine=false;
        public int DwgColor=0;
        private static string PathName=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MaxToolsPrint","Print","preferences.xml");
        public static PrintPreferences Load(){
            var p=new PrintPreferences();try{
                var e=XElement.Load(PathName);p.Printer=(string)e.Attribute("printer")??"";p.Paper=(string)e.Attribute("paper")??"";p.DwgSetup=(string)e.Attribute("dwgSetup")??"";
                p.Preview=(bool?)e.Attribute("preview")??true;p.Color=(bool?)e.Attribute("color")??true;p.Combine=(bool?)e.Attribute("combine")??false;
                p.EditableFolder=(string)e.Attribute("editableFolder")??"";p.EditableDwg=(bool?)e.Attribute("editableDwg")??true;p.EditableDxf=(bool?)e.Attribute("editableDxf")??false;
                p.DwgColor=Math.Max(0,Math.Min(2,(int?)e.Attribute("dwgColor")??0));
            }catch{}return p;
        }
        public void Save(){string temp=null;try{
            var path=PathName;Directory.CreateDirectory(Path.GetDirectoryName(path));temp=path+Guid.NewGuid().ToString("N")+".tmp";
            new XElement("Print",new XAttribute("printer",Printer??""),new XAttribute("paper",Paper??""),new XAttribute("dwgSetup",DwgSetup??""),new XAttribute("preview",Preview),new XAttribute("color",Color),new XAttribute("combine",Combine),new XAttribute("dwgColor",DwgColor),new XAttribute("editableFolder",EditableFolder??""),new XAttribute("editableDwg",EditableDwg),new XAttribute("editableDxf",EditableDxf)).Save(temp);
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }catch(Exception ex){PrintPdfStore.Log("PREFERENCES " + ex.Message);}finally{if(temp!=null)try{File.Delete(temp);}catch{}}}
        public static IList<PrintPaper> ReadPapers(string printer){
            if(string.IsNullOrWhiteSpace(printer))return new List<PrintPaper>();
            var settings=new System.Drawing.Printing.PrinterSettings{PrinterName=printer};
            if(!settings.IsValid)throw new InvalidOperationException("Принтер недоступен: "+printer);
            var result=new List<PrintPaper>();
            foreach(System.Drawing.Printing.PaperSize size in settings.PaperSizes){
                if(size.Width<=0||size.Height<=0)continue;
                var paper=new PrintPaper{Name=size.PaperName,Width=size.Width*0.254,Height=size.Height*0.254,RawKind=size.RawKind};
                // Driver dimensions are advisory; avoid per-format DEVMODE/printable-area
                // calls, which can stall remote queues. Revit reads its own list when printing.
                result.Add(paper);
            }
            return result;
        }
    }
}
