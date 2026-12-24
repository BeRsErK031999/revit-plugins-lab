using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using MaxToolsPrint.Revit;
static class Program {
    static void Check(bool condition,string label){if(!condition)throw new Exception(label);Console.WriteLine("PASS "+label);}
    static void Main(){
        Check(PrintJobRules.OutputFormats(true,true,true,false)=="PDF + DWG","PDF and DWG after saving editable formats");
        Check(PrintJobRules.OutputFormats(false,true,true,false)=="DWG","DWG alone after saving editable formats");
        Check(PrintJobRules.OutputFormats(true,false,true,true)=="PDF","disabled CAD does not export saved formats");
        Check(PrintJobRules.OutputFormats(false,true,true,true)=="DWG + DXF","CAD only");
        Check(PrintJobRules.OutputFormats(true,true,false,true)=="PDF + DXF","PDF and DXF");
        Check(PrintJobRules.OutputFormats(false,false,true,true)==""&&PrintJobRules.OutputFormats(false,true,false,false)=="","nothing selected");
        Check(!PrintJobRules.IsSingleRequested(Enumerable.Range(1,34).ToList(),1)&&!PrintJobRules.ValidSheetOutput(34)&&PrintJobRules.ValidSheetOutput(1),"reject 34 views and 34 pages for one sheet");
        Check(PrintJobRules.IsSingleRequested(new[]{42},42),"one selected sheet");
        Check(!PrintJobRules.IsSingleRequested(new[]{42,43},42)&&!PrintJobRules.IsSingleRequested(new[]{43},42),"reject old or multiple sheets");
        Check(PrintJobRules.MatchesAppliedPaper("A2","A2",true,true,100),"applied format orientation and scale");
        Check(!PrintJobRules.MatchesAppliedPaper("A2","A4",true,true,100)&&!PrintJobRules.MatchesAppliedPaper("A2","A2",true,false,100)&&!PrintJobRules.MatchesAppliedPaper("A2","A2",true,true,90),"reject A4 reset orientation or scale");
        Check(PrintJobRules.IsPdf24Queue("PDF24")&&PrintJobRules.IsPdf24Queue("PDF24 (redirected 4)"),"PDF24 native queue detection");
        Check(PrintJobRules.DriverManagesPdfSave("PDF24",false)&&PrintJobRules.DriverManagesPdfSave("PDFCreator",false),"native PDF drivers own file output");
        Check(!PrintJobRules.DriverManagesPdfSave("Microsoft Print to PDF",true)&&!PrintJobRules.DriverManagesPdfSave("HP LaserJet",false),"explicit file output preserved");
        Check(PrintJobRules.DriverManagesPdfSave("Custom PDF",true),"Revit virtual PDF output");
        var papers=new[]{new PrintPaper{Name="A4",Width=210,Height=297},new PrintPaper{Name="A3",Width=297,Height=420},new PrintPaper{Name="Custom",Width=600,Height=1000}};
        Check(PrintJobRules.SelectPaper(papers,297,210,null).Name=="A4","landscape A4");
        var native=PrintJobRules.NativePapers(new[]{"ISO A2","A3×3","A4","Unknown"},null);
        Check(native.Count==3&&PrintJobRules.SelectPaper(native,594,420,null).Name=="ISO A2","native list does not depend on Windows metadata");
        Check(PrintJobRules.SelectPaper(native,891,420,null).Name=="A3×3","native extended format recovered");
        var pdf24=PrintJobRules.NativePapers(new[]{"A4","A2x5 (594 x 2102) R","A3x3 (420 x 891)","A3x3 (420 x 891) R","A3A (297 x 420)","A3K (297 x 420)","A4x4 (297 x 841) R","A4x4 (297 x 841)"},null);
        Check(PrintJobRules.SelectPaper(pdf24,420,297,null).Name=="A3A (297 x 420)","PDF24 annotated A3 without Windows forms");
        Check(PrintJobRules.SelectPaper(pdf24,891,420,null).Name=="A3x3 (420 x 891)","PDF24 long paper not rotated duplicate");
        Check(PrintJobRules.SelectPaper(pdf24,841,297,null).Name=="A4x4 (297 x 841)","PDF24 explicit extended dimension");
        Check(PrintJobRules.SelectPaper(pdf24,2102,594,null).Name=="A2x5 (594 x 2102) R","PDF24 rotated-only form");
        Check(PrintJobRules.SamePaperFormat(pdf24,"A3A (297 x 420)","A3K (297 x 420)")&&!PrintJobRules.SamePaperFormat(pdf24,"A3A (297 x 420)","A4"),"paper aliases equivalent but A4 reset differs");
        // Exact names and raw dimensions from the user's PDF24 run.
        var actualDriver=PrintJobRules.NativePapers(new[]{"A4","A2","A2A (420 х 594)","A2K (594 х 420)","A3×3 (420 х 891)","А3х3 (420 х 891) R"},new[]{
            new PrintPaper{Name="A2",Width=420.1,Height=594.1,RawKind=66},
            new PrintPaper{Name="A2A (420 х 594)",Width=594.1,Height=420.1,RawKind=256},
            new PrintPaper{Name="A2K (594 х 420)",Width=420.1,Height=594.1,RawKind=257},
            new PrintPaper{Name="A3×3 (420 х 891)",Width=891,Height=420.1,RawKind=258},
            new PrintPaper{Name="А3х3 (420 х 891) R",Width=420.1,Height=891,RawKind=259}
        });
        var a2native=PrintJobRules.SelectPaper(actualDriver,594,420,null);
        Check(a2native.Name=="A2"&&PrintJobRules.DriverLandscape(a2native,true),"standard A2 wins over rotated alias with slightly better rounded dimensions");
        var a3long=PrintJobRules.SelectPaper(actualDriver,891,420,null);
        Check(a3long.Name=="А3х3 (420 х 891) R"&&PrintJobRules.DriverLandscape(a3long,true),"raw portrait form preferred for landscape extended sheet");
        var wide=actualDriver.First(x=>x.Name=="A3×3 (420 х 891)");
        Check(!PrintJobRules.DriverLandscape(wide,true)&&PrintJobRules.DriverLandscape(wide,false),"already-wide form not rotated twice");


        Check(PrintJobRules.NextLargerPaper(native,900,450)==null,"no fictitious paper added");

        Check(PrintJobRules.SelectPaper(papers,297,420,null).Name=="A3","portrait A3");
        Check(PrintJobRules.SelectPaper(papers,1000,600,null).Name=="Custom","nonstandard and reversed");
        Check(PrintJobRules.SelectPaper(papers,210,297,"A3").Name=="A3","explicit larger");
        bool reject=false;try{PrintJobRules.SelectPaper(papers,220,330,null);}catch(InvalidOperationException){reject=true;}Check(reject,"no automatic format substitution");
        reject=false;try{PrintJobRules.SelectPaper(papers,297,420,"A4");}catch(InvalidOperationException){reject=true;}Check(reject,"reject smaller explicit format");
        Check(PrintJobRules.IsKnownPdfQueue("PDF24")&&PrintJobRules.IsKnownPdfQueue("Microsoft Print to PDF (перенаправлено 19)"),"PDF queues identified for device printing");
        Check(!PrintJobRules.IsKnownPdfQueue("HP LaserJet")&&!PrintJobRules.IsKnownPdfQueue("PDF24 text printer"),"physical queue not misclassified");
        var large=new[]{new PrintPaper{Name="A1",Width=594,Height=841},new PrintPaper{Name="A0",Width=841,Height=1189},new PrintPaper{Name="A1+",Width=609,Height=914},new PrintPaper{Name="Long but narrow",Width=500,Height=2000}};
        Check(PrintJobRules.NextLargerPaper(large,874.7,557.7).Name=="A1+","reported nonstandard PDF uses smallest fitting paper");
        Check(PrintJobRules.NextLargerPaper(large,557.7,874.7).Name=="A1+","rotated fallback same paper");
        Check(PrintJobRules.NextLargerPaper(large,1300,900)==null,"no smaller paper fallback");
        Check(PrintJobRules.IsDriverIncompatibleNotice("", "Microsoft Print to PDF - не может быть использовано с настройками печати PDFCreator_Умолч 1. Будут установлены <сеансные> настройки."),"Russian converted driver notice recognized");
        Check(!PrintJobRules.IsDriverIncompatibleNotice("", "Не удалось напечатать. Измените настройки."),"other print errors not suppressed");
        Check(PrintJobRules.SamePage(210.4,297.2,210,297)&&!PrintJobRules.SamePage(297,210,210,297),"PDF dimensions and orientation");
        Check(PrintJobRules.PrintableAreaIssue(210,297,200,287)!=null,"PDF driver margins reported");
        Check(!PrintJobRules.BlocksForPrintableArea(true,210,297,200,287),"PDF driver margins do not block nominal paper");
        Check(PrintJobRules.BlocksForPrintableArea(false,210,297,200,287),"physical printer margins still block");
        Check(PrintJobRules.PrintableAreaIssue(210,297,210,297)==null,"borderless printer");
        Check(PrintJobRules.PrintableAreaIssue(210,297,0,0)!=null&&!PrintJobRules.BlocksForPrintableArea(true,210,297,0,0),"unknown PDF area is diagnostic only");
        var cache=new PrintPreviewCache<string>(2);cache.Put("a","A");cache.Put("b","B");Check(cache.TryGet("a",out var a)&&a=="A","cache hit");
        cache.Put("c","C");Check(!cache.TryGet("b",out _)&&cache.TryGet("a",out _),"LRU");
        cache.Clear();Check(!cache.TryGet("a",out _),"invalidated cache");
        var visible=new[]{"A","C","B","D"};
        Check(string.Join(",",PrintJobRules.InclusiveRange(visible,"C","D"))=="C,B,D","Shift selection follows visible order");
        Check(string.Join(",",PrintJobRules.InclusiveRange(visible,"D","C"))=="C,B,D","reverse Shift selection");
        Check(PrintJobRules.InclusiveRange(visible,"hidden","C").Count==0,"hidden anchor not reused");
        var marks=new Dictionary<string,bool>{{"A",true},{"C",false},{"B",true},{"D",false},{"hidden",true}};
        bool toggle(string anchor,string end)=>PrintJobRules.ToggleRange(visible,anchor,end,x=>marks[x],(x,value)=>marks[x]=value);
        Check(toggle("C","D")&&marks["C"]&&marks["B"]&&marks["D"],"Shift checks entire mixed range");
        Check(toggle("C","D")&&!marks["C"]&&!marks["B"]&&!marks["D"]&&marks["A"]&&marks["hidden"],"repeated Shift clears range only");
        Check(toggle("D","C")&&marks["C"]&&marks["B"]&&marks["D"],"reverse Shift checks");
        Check(toggle("D","C")&&!marks["C"]&&!marks["B"]&&!marks["D"]&&marks["A"],"reverse Shift clears");
        Check(!toggle("hidden","B")&&!marks["B"]&&marks["hidden"],"missing anchor falls back without changing other marks");
        Check(toggle("B","B")&&marks["B"]&&toggle("B","B")&&!marks["B"],"Shift single endpoint toggles");
        Check(string.Join(",",PrintJobRules.Neighbours(new[]{1,2,3,4,5},3))=="4,2,5,1","visible neighbour priority");
        Check(PrintImageStore.FileFor("old","A")!=PrintImageStore.FileFor("new","A"),"revision isolation");
        var tmp=Directory.CreateTempSubdirectory();
        try{
            var input=Path.Combine(tmp.FullName,"source");
            var output=input+".png";
            File.WriteAllText(input,"preview");
            PrintImageStore.CopyAtomic(input,output);
            Check(File.ReadAllText(output)=="preview","atomic persistent copy");
            PrintImageStore.Trim(tmp.FullName,1);
            Check(!File.Exists(output),"disk budget");
        }finally{tmp.Delete(true);}
        Check(PrintJobRules.SizeLabel(841,594)=="A1"&&PrintJobRules.SizeLabel(594,841)=="A1","sheet orientation");
        Check(PrintJobRules.SizeLabel(1150,420)=="1150 × 420 мм"&&PrintJobRules.SizeLabel(0,0)=="—","custom sheet size");
        Check(PrintJobRules.SizeLabel(891,420)=="A3×3"&&PrintJobRules.SizeLabel(420,891)=="A3×3","extended A3 both orientations");
        Check(PrintJobRules.SizeLabel(297,630)=="A4×3"&&PrintJobRules.SizeLabel(1190,420)=="A3×4","extended A4 and rounded A3");
        Check(PrintJobRules.SizeLabel(420,594)=="A2"&&PrintJobRules.SizeLabel(297,420)=="A3","standard sizes take priority");
        var bandRows=new[]{1,2,3,4,5,6};
        var bands=PrintRangeBand.Build(bandRows,x=>x<5?"A":"B",x=>true,x=>x==1,false);
        Check(bands[2].Start==0&&bands[2].End==0&&bands[2].Last==3&&bands[4].First==4,"continuous range stops at volume");
        bands=PrintRangeBand.Build(bandRows,x=>"A",x=>x!=3,x=>false,true);
        Check(bands[0].Start==1&&bands[1].Last==1&&bands[2]==null&&bands[3].First==3&&bands[3].Start==5,"reverse expansion and gap");
        bands=PrintRangeBand.Build(bandRows,x=>"A",x=>x<=2,x=>x==2,false);
        Check(bands[0].Start==1&&bands[0].Changed&&bands[1].First==0,"adjacent manual checks merge upwards");
        Check(!InstallScope.Blocks("me","other",1,2,"2024","2024"),"other user");
        Check(!InstallScope.Blocks("me","other",1,1,"2024","2024"),"other user same session");
        Check(InstallScope.Blocks("me","me",1,2,"2024","2024"),"same account other session");
        Check(!InstallScope.Blocks("me",null,1,2,"2024",null),"foreign session fallback");
        Check(InstallScope.Blocks("me",null,1,1,"2024",null),"unknown own session");
        Check(!InstallScope.Blocks("me","me",1,1,"2024","2022"),"different version");
        Check(RestartScope.Decide("me","me",1,1,"2024","2024")==RestartAction.Close,"restart selected version current account and session");
        Check(RestartScope.Decide("me","other",1,1,"2024","2024")==RestartAction.Ignore,"restart ignores other account");
        Check(RestartScope.Decide("me","me",1,2,"2024","2024")==RestartAction.Ignore,"restart ignores other Windows session");
        Check(RestartScope.Decide("me","me",1,1,"2024","2022")==RestartAction.Ignore,"restart ignores different version");
        Check(RestartScope.Decide("me",null,1,1,"2024","2024")==RestartAction.Uncertain,"restart never closes unidentified owner");
        Check(RestartScope.Decide("me","me",1,1,"2024",null)==RestartAction.Uncertain,"restart never closes unidentified version");
        Check(RestartScope.Decide("me","me",1,null,"2024","2024")==RestartAction.Uncertain,"restart never closes unidentified session");
        TestPdf();
        Check(PrintJobRules.PreviewDelayMs==200&&PrintJobRules.PreviewPixels==1800,"preview controls");
        Check(PrintMotion.Ease(0)==0&&PrintMotion.Ease(1)==1&&PrintMotion.Ease(.5)==.5,"motion exact start and finish");
        Check(PrintMotion.Ease(.25)<.25&&PrintMotion.Ease(.75)>.75,"ease in and out");
        Check(PrintMotion.PreviewMs==473&&PrintMotion.TomMs==355&&PrintMotion.SelectionMs==PrintMotion.TomMs,"10 percent faster panel and group");
        Check(PrintJobRules.ProgressLabel("PDF",1,2,"7","План")=="PDF · лист 1 из 2 · 7 — План","PDF sheet position within format");
        Check(PrintJobRules.CanMerge(3,3,false)&&!PrintJobRules.CanMerge(3,2,false)
            && !PrintJobRules.CanMerge(3,3,true)&&!PrintJobRules.CanMerge(0,0,false),"only complete PDF sets merge");
        Check(PrintJobRules.NeedsNamedSetting(true,true,"PDF24")&&!PrintJobRules.NeedsNamedSetting(true,true,"Microsoft Print to PDF"),"PDF24 pins paper through submission");
        Check(PrintMotion.BandProgress(.25)==.0625&&PrintMotion.BandProgress(.75)==.9375,"same cubic ease in/out as volume");
        bands=PrintRangeBand.Build(bandRows,x=>"A",x=>true,x=>x==1||x==6,false);
        Check(bands[3].Start==0&&bands[3].End==0&&bands[3].Last==5&&bands[3].Changed,"animate across gap between marked endpoints");
        Check(PrintMotion.BandProgress(0)==0&&Math.Abs(PrintMotion.BandProgress(.5)-.5)<.001&&PrintMotion.BandProgress(1)==1,"shared band clock boundaries");
        Check(PrintJobRules.NeedsNamedSetting(true,false)&&PrintJobRules.NeedsNamedSetting(false,true)&&!PrintJobRules.NeedsNamedSetting(true,true),"local A2 and global A4 require named setting");
        Check(PrintMotion.Ease(.01)<.00002&&1-PrintMotion.Ease(.99)<.00002,"quintic gentle start/end");
        for(int i=1;i<=100;i++)CheckMonotonicMotion(i);

        Check(PrintMotion.PreviewStar(0)==0&&PrintMotion.PreviewStar(1)==1&&Math.Abs(PrintMotion.PreviewStar(.5)-1.0/3)<1e-8,"preview maintains linear visible fraction");
        Check(PrintMotion.TomHeight(240,10,32,600)==240&&PrintMotion.TomHeight(0,1000,32,600)==600,"group motion uses captured or bounded visible height");

    }
    static void CheckMonotonicMotion(int i){
        var a=PrintMotion.Ease((i-1)/100.0);var b=PrintMotion.Ease(i/100.0);
        if(b<a||b>1||a<0)throw new Exception("motion must be monotonic and bounded");
    }
    static void TestPdf(){
        var dir=Path.Combine(Path.GetTempPath(),"MaxTools-print-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try{
            string a=Path.Combine(dir,"a.pdf"),b=Path.Combine(dir,"b.pdf"),c=Path.Combine(dir,"c.pdf"),combined=Path.Combine(dir,"combined.pdf"),updated=Path.Combine(dir,"updated.pdf");
            void Page(string path,double width,double height){using(var doc=new PdfDocument()){var p=doc.AddPage();p.Width=PdfSharp.Drawing.XUnit.FromMillimeter(width);p.Height=PdfSharp.Drawing.XUnit.FromMillimeter(height);doc.Save(path);}}
            var example=Path.Combine(dir,"A2-A3-A2.pdf");
            Page(a,594,420);Page(b,420,297);Page(c,594,420);
            PrintPdfStore.Combine(new[]{a,b,c},example);
            using(var doc=PdfReader.Open(example,PdfDocumentOpenMode.Import)){
                Check(doc.PageCount==3&&Math.Abs(doc.Pages[0].Width.Millimeter-594)<.1&&Math.Abs(doc.Pages[1].Width.Millimeter-420)<.1&&Math.Abs(doc.Pages[2].Width.Millimeter-594)<.1,"PDF24 A2 A3 A2 page sequence");
            }
            Page(a,210,297);Page(b,420,297);Page(c,600,1000);
            PrintPdfStore.Combine(new[]{b,a},combined);
            Check(PrintPdfStore.ReadCount(combined)==2,"combine pages");
            string multi=Path.Combine(dir,"multi.pdf");
            PrintPdfStore.Combine(new[]{combined,c},multi);
            Check(PrintPdfStore.ReadCount(multi)==3,"multi-page driver output is preserved");
            using(var doc=PdfReader.Open(multi,PdfDocumentOpenMode.Import)){
                Check(Math.Abs(doc.Pages[0].Width.Millimeter-420)<.1&&Math.Abs(doc.Pages[1].Width.Millimeter-210)<.1&&Math.Abs(doc.Pages[2].Width.Millimeter-600)<.1,"multi-page output order and sizes");
            }

            using(var doc=PdfReader.Open(combined,PdfDocumentOpenMode.Import)){
                Check(Math.Abs(doc.Pages[0].Width.Millimeter-420)<.1&&Math.Abs(doc.Pages[1].Width.Millimeter-210)<.1,"PDF mixed size and order preserved");
            }
            string hash=PrintPdfStore.Fingerprint(combined);
            PrintPdfStore.ReplacePages(combined,updated,2,new Dictionary<int,string>{{2,c}});
            Check(PrintPdfStore.Fingerprint(combined)==hash,"original PDF unchanged before publication");
            using(var doc=PdfReader.Open(updated,PdfDocumentOpenMode.Import)){
                Check(doc.PageCount==2&&Math.Abs(doc.Pages[0].Width.Millimeter-420)<.1&&Math.Abs(doc.Pages[1].Width.Millimeter-600)<.1,"replace only specified page preserves other pages");
            }
        }finally{Directory.Delete(dir,true);}
    }
}
