using System;
using System.Collections.Generic;
using System.Linq;
namespace MaxToolsPrint.Revit
{
    internal sealed class PrintPaper
    {
        public string Name { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        // Raw orientation from Windows DeviceCapabilities/PrinterSettings is
        // independent of the descriptive dimensions embedded in the form name.
        public double NativeWidth,NativeHeight;
        public int RawKind;
        public double PortraitPrintableWidth,PortraitPrintableHeight,LandscapePrintableWidth,LandscapePrintableHeight;
        public override string ToString() => Name + " (" + Width.ToString("0.#") + " × " + Height.ToString("0.#") + " мм)";
    }
    internal sealed class PrintRangeBand
    {
        internal int First,Last,Index,Start,End;
        internal bool Changed=>First!=Start||Last!=End;
        internal static PrintRangeBand[] Build<T>(IList<T> rows,Func<T,string> group,Func<T,bool> marked,Func<T,bool> previous,bool backwards){
            var result=new PrintRangeBand[rows.Count];
            for(int i=0;i<rows.Count;){
                if(!marked(rows[i])){i++;continue;}
                int first=i,start=-1,end=-1;
                while(i<rows.Count&&marked(rows[i])&&group(rows[i])==group(rows[first])){
                    if(previous(rows[i])){
                        if(start<0)start=end=i;
                        else if(i==end+1)end=i;
                        else if(backwards)start=end=i;
                    }
                    i++;
                }
                if(start<0)start=end=backwards?i-1:first;
                for(int k=first;k<i;k++)result[k]=new PrintRangeBand{First=first,Last=i-1,Index=k,Start=start,End=end};
            }
            return result;
        }
    }
    internal static class PrintMotion
    {
        public const int PreviewMs=473, TomMs=355, SelectionMs=TomMs;
        public static double BandProgress(double t){
            t=Math.Max(0,Math.Min(1,t));
            return t<.5?4*t*t*t:1-4*(1-t)*(1-t)*(1-t);
        }
        public static double Ease(double t){
            t=Math.Max(0,Math.Min(1,t));
            // Zero velocity and acceleration at both ends of the slide.
            return t*t*t*(t*(6*t-15)+10);
        }
        // Left column stays 1*. Its companion occupies progress/2 of the
        // width available after the gap. This keeps the visible edge moving
        // smoothly rather than easing twice through the star-sizing ratio.
        public static double PreviewStar(double progress){
            progress=Math.Max(0,Math.Min(1,progress));
            return progress/(2-progress);
        }
        // Virtualized groups may contain thousands of rows. Animate only up
        // to the visible viewport rather than measuring every unrealized row.
        public static double TomHeight(double captured,int count,double rowHeight,double viewport){
            double estimate=captured>0?captured:Math.Max(1,count)*Math.Max(1,rowHeight);
            return Math.Max(1,Math.Min(estimate,Math.Max(rowHeight,viewport)));
        }
    }
    internal static class PrintJobRules
    {
        public static bool NeedsNamedSetting(bool localMatches,bool globalMatches,string printer=null)
            => IsPdf24Queue(printer)||!localMatches||!globalMatches;
        public static string SizeLabel(double width,double height){
            if(!(width>0&&height>0))return "—";
            int[] sides={1189,841,594,420,297,210,148,105,74,52,37,26};
            for(int i=0;i<sides.Length-1;i++)
                if(Math.Abs(Math.Max(width,height)-sides[i])<=1 && Math.Abs(Math.Min(width,height)-sides[i+1])<=1)
                    return "A"+i;
            // Extended sheets use the long side of the base sheet and multiples
            // of its short side. Accept both rounded and exact modular lengths.
            double shortSide=Math.Min(width,height),longSide=Math.Max(width,height);
            for(int i=0;i<=4;i++){
                if(Math.Abs(shortSide-sides[i])>1)continue;
                int count=(int)Math.Round(longSide/sides[i+1]);
                if(count<2)continue;
                if(Math.Abs(longSide-count*sides[i+1])<=2||
                   Math.Abs(longSide-count*1000*Math.Pow(2,-0.25-i/2.0))<=2)
                    return "A"+i+"×"+count;
            }
            return string.Format("{0:0} × {1:0} мм",width,height);
        }
        public static string OutputFormats(bool pdf,bool editable,bool dwg,bool dxf)
        {
            var formats=new List<string>();
            if(pdf)formats.Add("PDF");
            if(editable&&dwg)formats.Add("DWG");
            if(editable&&dxf)formats.Add("DXF");
            return string.Join(" + ",formats);
        }
        public const int PreviewPixels = 1800, PreviewDelayMs = 200, PreviewCacheLimit = 12;
        public const double PaperToleranceMm = 1.5;
        public static IEnumerable<T> Neighbours<T>(IList<T> rows,T selected){
            int i=rows.IndexOf(selected);
            if(i<0){foreach(var row in rows)yield return row;yield break;}
            for(int d=1;d<rows.Count;d++){
                if(i+d<rows.Count)yield return rows[i+d];
                if(i>=d)yield return rows[i-d];
            }
        }
        public static List<T> InclusiveRange<T>(IList<T> visible,T anchor,T end)
        {
            int a=visible.IndexOf(anchor),b=visible.IndexOf(end);
            if(a<0||b<0)return new List<T>();
            return visible.Skip(Math.Min(a,b)).Take(Math.Abs(a-b)+1).ToList();
        }
        // A Shift gesture applies the inverse of the clicked endpoint's original mark
        // to the entire inclusive range. It never flips individual mixed marks.
        public static bool ToggleRange<T>(IList<T> visible,T anchor,T end,Func<T,bool> isMarked,Action<T,bool> setMarked)
        {
            var range=InclusiveRange(visible,anchor,end);
            if(range.Count==0)return false;
            bool mark=!isMarked(end);
            foreach(var entry in range)setMarked(entry,mark);
            return true;
        }
        public static bool IsSingleRequested<T>(IList<T> actual,T expected)
            => actual!=null&&actual.Count==1&&EqualityComparer<T>.Default.Equals(actual[0],expected);
        public static bool MatchesAppliedPaper(string expected,string actual,bool landscape,bool actualLandscape,int zoom)
            => !string.IsNullOrEmpty(expected)&&string.Equals(expected,actual,StringComparison.OrdinalIgnoreCase)&&landscape==actualLandscape&&zoom==100;
        public static PrintPaper SelectPaper(IEnumerable<PrintPaper> papers, double width, double height, string explicitName)
        {
            if (!(width > 0) || !(height > 0)) throw new InvalidOperationException("Не определён размер листа.");
            double a = Math.Min(width, height), b = Math.Max(width, height);
            var candidates = papers.Where(p => p.Width > 0 && p.Height > 0);
            if (!string.IsNullOrEmpty(explicitName)) candidates = candidates.Where(p => string.Equals(p.Name, explicitName, StringComparison.OrdinalIgnoreCase));
            var match = candidates.Where(p => {
                double x = Math.Min(p.Width,p.Height), y = Math.Max(p.Width,p.Height);
                return string.IsNullOrEmpty(explicitName) ? Math.Abs(x-a)<=PaperToleranceMm&&Math.Abs(y-b)<=PaperToleranceMm : x+PaperToleranceMm>=a&&y+PaperToleranceMm>=b;
            }).OrderBy(p=>string.IsNullOrEmpty(explicitName)?PaperNamePriority(p.Name):0)
              .ThenBy(p=>p.NativeWidth>0&&p.NativeHeight>0&&p.NativeWidth>p.NativeHeight?1:0)
              .ThenBy(p => Math.Abs(Math.Min(p.Width,p.Height)-a)+Math.Abs(Math.Max(p.Width,p.Height)-b))
              .ThenBy(p=>(p.Name??"").TrimEnd().EndsWith(" R",StringComparison.OrdinalIgnoreCase)?1:0)
              .ThenBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if(match==null) throw new InvalidOperationException("Нет подходящего формата бумаги для листа " + width.ToString("0.#") + " × " + height.ToString("0.#") + " мм. Выберите другой принтер или явно больший формат (масштаб 100%).");
            return match;
        }
        // Revit's PaperSize exposes only Name. Recover standard sizes from this
        // list even when the optional Windows driver enumeration is slow or unavailable.
        public static PrintPaper InferPaper(string name)
        {
            // PDF24 exposes forms such as A3x3 (420 x 891), A3A (297 x 420),
            // A4x4 (297 x 841) R. The explicit dimensions are authoritative.
            var dimensions=System.Text.RegularExpressions.Regex.Match(name??"", @"\(\s*(\d+(?:[.,]\d+)?)\s*[xх×*]\s*(\d+(?:[.,]\d+)?)\s*(?:mm|мм)?\s*\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if(dimensions.Success){
                double w,h;
                var culture=System.Globalization.CultureInfo.InvariantCulture;
                if(double.TryParse(dimensions.Groups[1].Value.Replace(',','.'),System.Globalization.NumberStyles.AllowDecimalPoint,culture,out w)
                    &&double.TryParse(dimensions.Groups[2].Value.Replace(',','.'),System.Globalization.NumberStyles.AllowDecimalPoint,culture,out h)
                    &&w>=50&&h>=50&&w<=20000&&h<=20000)return new PrintPaper{Name=name,Width=w,Height=h};
            }
            var match=System.Text.RegularExpressions.Regex.Match(name??"", @"^(?:ISO\s+)?[AА]([0-5])(?:\s*[xх×*]\s*(\d{1,2})|[AKАК])?(?:\s+R)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if(!match.Success)return null;
            int i=int.Parse(match.Groups[1].Value);
            int n=match.Groups[2].Success?int.Parse(match.Groups[2].Value):1;
            if(n<1)return null;
            int[] sides={1189,841,594,420,297,210,148};
            return new PrintPaper{Name=name,Width=n>1?sides[i]:sides[i+1],Height=n>1?sides[i+1]*n:sides[i]};
        }
        // Revit's names remain authoritative. Windows metadata enriches
        // unknown forms, never prevents using an explicit size in a driver label.
        public static List<PrintPaper> NativePapers(IEnumerable<string> names,IEnumerable<PrintPaper> windows)
        {
            var list=(windows??Enumerable.Empty<PrintPaper>()).ToList();
            return names.Distinct(StringComparer.OrdinalIgnoreCase).Select(name=>{
                var inferred=InferPaper(name);
                var exact=list.FirstOrDefault(p=>string.Equals(p.Name.Trim(),name.Trim(),StringComparison.OrdinalIgnoreCase));
                PrintPaper result=inferred!=null&&name.Contains("(")?inferred:exact!=null?new PrintPaper{Name=name,Width=exact.Width,Height=exact.Height}:inferred;
                if(result!=null&&exact!=null){
                    result.NativeWidth=exact.Width;result.NativeHeight=exact.Height;result.RawKind=exact.RawKind;
                }
                return result;
            }).Where(p=>p!=null).ToList();
        }
        // Prefer normal native forms over duplicate rotated variants.
        private static int PaperNamePriority(string name)
        {
            if(System.Text.RegularExpressions.Regex.IsMatch(name??"", @"^[AА][0-5]$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))return 0;
            return 1;
        }
        public static bool DriverLandscape(PrintPaper paper,bool sheetLandscape)
        {
            // A form such as A2A or A3×3 is already wide in the Windows driver.
            // Applying Landscape to a wide form rotates it a second time.
            return paper!=null&&paper.NativeWidth>0&&paper.NativeHeight>0&&paper.NativeWidth>paper.NativeHeight?!sheetLandscape:sheetLandscape;
        }
        public static bool SamePaperFormat(IEnumerable<PrintPaper> papers,string requested,string actual)
        {
            if(string.Equals(requested,actual,StringComparison.OrdinalIgnoreCase))return true;
            var a=papers.FirstOrDefault(x=>string.Equals(x.Name,requested,StringComparison.OrdinalIgnoreCase));
            var b=papers.FirstOrDefault(x=>string.Equals(x.Name,actual,StringComparison.OrdinalIgnoreCase));
            return a!=null&&b!=null&&SamePage(Math.Min(a.Width,a.Height),Math.Max(a.Width,a.Height),Math.Min(b.Width,b.Height),Math.Max(b.Width,b.Height));
        }
        // Revit classifies many third-party and redirected PDF queues as None.
        // Match only recognizable PDF queue names; a physical queue retains hard margin checks.
        public static string ProgressLabel(string format,int ordinal,int total,string number,string name)
            => format+" · лист "+ordinal+" из "+total+" · "+number+" — "+name;
        public static bool ValidSheetOutput(int pages)=>pages==1;
        public static bool CanMerge(int expected,int received,bool cancelled)
            => expected>0&&expected==received&&!cancelled;
        public static bool IsPdf24Queue(string printer)=>MatchesQueueName(printer,"PDF24");
        private static bool MatchesQueueName(string printer,string name)
            => !string.IsNullOrWhiteSpace(printer)&&(string.Equals(printer.Trim(),name,StringComparison.OrdinalIgnoreCase)
                ||printer.Trim().StartsWith(name+" (",StringComparison.OrdinalIgnoreCase));
        // Microsoft Print to PDF ordinarily accepts an explicit PrintToFileName.
        // PDF24/PDFCreator own their PDF save process (the native Revit checkbox
        // is not the spool-to-file switch for these drivers).
        public static bool DriverManagesPdfSave(string printer,bool virtualPdf)
            => !MatchesQueueName(printer,"Microsoft Print to PDF")
                &&(virtualPdf||IsPdf24Queue(printer)||MatchesQueueName(printer,"PDFCreator")||MatchesQueueName(printer,"Adobe PDF"));
        public static bool IsKnownPdfQueue(string printer)
        {
            if(string.IsNullOrWhiteSpace(printer))return false;
            return new[]{"PDF24","PDFCreator","Microsoft Print to PDF","Adobe PDF"}.Any(name=>
                string.Equals(printer.Trim(),name,StringComparison.OrdinalIgnoreCase)
                ||printer.Trim().StartsWith(name+" (",StringComparison.OrdinalIgnoreCase));
        }
        // Fallback is deliberately separate from strict matching: the caller must ask before
        // using a paper that differs from the requested sheet dimensions.
        public static PrintPaper NextLargerPaper(IEnumerable<PrintPaper> papers,double width,double height)
        {
            double a=Math.Min(width,height),b=Math.Max(width,height);
            return papers.Where(p=>p.Width>0&&p.Height>0&&Math.Min(p.Width,p.Height)+PaperToleranceMm>=a
                &&Math.Max(p.Width,p.Height)+PaperToleranceMm>=b)
                .OrderBy(p=>p.Width*p.Height)
                .ThenBy(p=>Math.Abs(Math.Min(p.Width,p.Height)-a)+Math.Abs(Math.Max(p.Width,p.Height)-b))
                .ThenBy(p=>PaperNamePriority(p.Name)).ThenBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        // Some Revit builds surface the converted message without the journal's message ID.
        // Match only the complete informational wording of this specific warning.
        public static bool IsDriverIncompatibleNotice(string id,string message)
        {
            if(string.Equals(id,"String_Revit_DriverIncompatible",StringComparison.Ordinal)
                ||string.Equals(id,"TaskDialog_String_Revit_DriverIncompatible",StringComparison.Ordinal)
                ||string.Equals(id,"TaskDialog_DriverIncompatible",StringComparison.Ordinal))return true;
            if(string.IsNullOrWhiteSpace(message))return false;
            var m=System.Text.RegularExpressions.Regex.Replace(message,@"\s+"," ").ToLowerInvariant();
            return (m.Contains("не может быть использовано с настройками печати")&&m.Contains("будут установлены")&&m.Contains("сеансные")&&m.Contains("настройки"))
                || (m.Contains("cannot be used with")&&m.Contains("print settings")&&m.Contains("in-session")&&m.Contains("will be"));
        }
        // A driver's GDI printable rectangle includes margins and can be unreliable for PDF output.
        // Paper selection and final PDF page geometry remain separate, mandatory checks.
        public static string PrintableAreaIssue(double width,double height,double usableWidth,double usableHeight)
        {
            if(!(usableWidth>0)||!(usableHeight>0))return "Драйвер не сообщил печатную область.";
            if(width>usableWidth+PaperToleranceMm||height>usableHeight+PaperToleranceMm)
                return "Лист "+width.ToString("0.#")+" × "+height.ToString("0.#")+" мм; печатная область драйвера "+usableWidth.ToString("0.#")+" × "+usableHeight.ToString("0.#")+" мм.";
            return null;
        }
        public static bool BlocksForPrintableArea(bool pdf,double width,double height,double usableWidth,double usableHeight)
            => !pdf&&usableWidth>0&&usableHeight>0&&PrintableAreaIssue(width,height,usableWidth,usableHeight)!=null;
        public static bool SamePage(double w, double h, double expectedW, double expectedH) => Math.Abs(w-expectedW)<=PaperToleranceMm && Math.Abs(h-expectedH)<=PaperToleranceMm;
    }
    internal sealed class PrintPreviewCache<T> where T:class
    {
        private readonly int _limit;
        private readonly Dictionary<string,T> _items = new Dictionary<string,T>();
        private readonly LinkedList<string> _order = new LinkedList<string>();
        public PrintPreviewCache(int limit) { if(limit<1)throw new ArgumentOutOfRangeException(nameof(limit));_limit=limit; }
        public bool TryGet(string key,out T value) { if(!_items.TryGetValue(key,out value))return false;_order.Remove(key);_order.AddLast(key);return true; }
        public void Put(string key,T value) { _items[key]=value;_order.Remove(key);_order.AddLast(key);while(_order.Count>_limit){_items.Remove(_order.First.Value);_order.RemoveFirst();} }
        public void Remove(string key){_items.Remove(key);_order.Remove(key);}
        public void Clear(){_items.Clear();_order.Clear();}
    }
}
