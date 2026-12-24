using System;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Reflection;
using System.Drawing;
using System.Windows.Forms;
using System.Xml.Linq;

internal sealed class Setup : Form
{
    const string Id="98F0261A-67EB-4227-BC11-12397AF4B1D0";
    readonly ComboBox year=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList};
    readonly Label state=new Label {AutoSize=false};
    bool busy;
    [STAThread] static void Main(){
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Setup());
    }
    Setup(){
        Text="MaxTools Print  •  0.9.355";
        Font=new Font("Segoe UI",10);
        AutoScaleMode=AutoScaleMode.Font;
        StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;
        BackColor=Color.White;
        ClientSize=new Size(500,278);
        Controls.Add(new Label{Text="Печать и экспорт листов",Font=new Font("Segoe UI",16,FontStyle.Bold),Left=22,Top=18,AutoSize=true});
        Controls.Add(new Label{Text="Можно установить при открытых экземплярах Revit. После установки перезапустите нужный Revit самостоятельно.",Left=24,Top=62,Width=458,Height=44});
        year.SetBounds(25,107,450,30);
        year.Items.AddRange(new object[]{"Revit 2022","Revit 2024"});
        year.SelectedIndexChanged+=delegate{Status();};
        Controls.Add(year);
        state.SetBounds(24,147,452,52); Controls.Add(state);
        year.SelectedIndex=Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Autodesk","Revit 2024"))?1:0;
        var install=new Button{Text="Установить / обновить",BackColor=Color.FromArgb(36,99,172),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};
        install.SetBounds(244,214,231,40);
        var remove=new Button{Text="Удалить",FlatStyle=FlatStyle.Flat};
        remove.SetBounds(25,214,120,40);
        Controls.Add(install); Controls.Add(remove);
        install.Click+=delegate{Apply(false);};
        remove.Click+=delegate{Apply(true);};
    }
    string Year=>year.SelectedIndex==0?"2022":"2024";
    string Manifest=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Autodesk","Revit","Addins",Year,"MaxToolsPrint.addin");
    string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MaxToolsPrint","Binaries",Year);
    void Status(){
        state.Text="Отдельный модуль для Revit "+Year+" ещё не установлен.";
        if(!File.Exists(Manifest))return;
        try{
            var dll=(string)XDocument.Load(Manifest).Root.Element("AddIn")?.Element("Assembly");
            state.Text=File.Exists(dll)?"Установленная версия: "+AssemblyName.GetAssemblyName(dll).Version.ToString(3)+" для Revit "+Year+".":"Регистрация есть, DLL не найдена. Установите заново.";
        }catch(Exception ex){state.Text="Не удалось прочитать установленную версию: "+ex.Message;}
    }
    void Apply(bool remove){
        if(busy)return;
        busy=true;
        foreach(Control control in Controls)if(control is Button||control==year)control.Enabled=false;
        try{

            if(File.Exists(Manifest)&& (string)XDocument.Load(Manifest).Root.Element("AddIn")?.Element("AddInId")!=Id)
                throw new IOException("Файл регистрации занят другой надстройкой. Изменения отменены.");
            string old=File.Exists(Manifest)?(string)XDocument.Load(Manifest).Root.Element("AddIn").Element("Assembly"):null;
            if(remove){
                Guard.Check(Year,Root,old);
                if(!File.Exists(Manifest)){Status();return;}
                if(MessageBox.Show(this,"Удалить MaxTools Print для Revit "+Year+"? Настройки и наборы сохранятся.",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                File.Delete(Manifest);
            }else{
                string folder=Path.Combine(Root,Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                string temp=Manifest+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{
                    using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("MaxToolsPrint.Payload"))
                    using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)){
                        foreach(var entry in zip.Entries){
                            if(entry.FullName!=Year+"/"+entry.Name||string.IsNullOrEmpty(entry.Name))continue;
                            using(var input=entry.Open())
                            using(var output=File.Create(Path.Combine(folder,entry.Name)))input.CopyTo(output);
                        }
                    }
                    var dll=Path.Combine(folder,"MaxToolsPrint"+Year+".dll");
                    if(!File.Exists(dll)||!File.Exists(Path.Combine(folder,"PdfSharp.dll")))throw new IOException("Неполный комплект DLL.");
                    Directory.CreateDirectory(Path.GetDirectoryName(Manifest));
                    new XDocument(new XElement("RevitAddIns",new XElement("AddIn",new XAttribute("Type","Application"),
                        new XElement("Name","MaxTools Print"),new XElement("Assembly",dll),new XElement("AddInId",Id),
                        new XElement("FullClassName","MaxToolsPrint.Revit.App"),new XElement("VendorId","MXTP"),
                        new XElement("VendorDescription","MaxTools Print")))).Save(temp);
                    if(File.Exists(Manifest))File.Replace(temp,Manifest,null);else File.Move(temp,Manifest);
                }catch{
                    try{File.Delete(temp);}catch{}
                    // A concurrently starting Revit may already have observed the registration.
                    // Keep the staged files, just as the main MaxTools installer does.
                    throw;
                }
            }
            if(remove&&!string.IsNullOrEmpty(old)){
                try{
                    var prior=new DirectoryInfo(Path.GetDirectoryName(old));
                    if(prior.Parent!=null && prior.Parent.FullName==Root && Guid.TryParseExact(prior.Name,"N",out var token)
                       && (prior.Attributes&FileAttributes.ReparsePoint)==0)prior.Delete(true);
                }catch(Exception ex){MessageBox.Show(this,"Не удалось убрать старые файлы: "+ex.Message);}
            }
            if(remove)state.Text="Модуль удалён.";else Status();
            if(!remove)MessageBox.Show(this,"MaxTools Print успешно установлен / обновлён.\nВсе открытые окна Revit оставлены открытыми. Перезапустите Revit "+Year+" самостоятельно, когда удобно.",Text,MessageBoxButtons.OK,MessageBoxIcon.Information);
        }catch(Exception ex){if(!IsDisposed)MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Error);}
        finally{
            busy=false;
            if(!IsDisposed)foreach(Control control in Controls)if(control is Button||control==year)control.Enabled=true;
        }
    }
}
