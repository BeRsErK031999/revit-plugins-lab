using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.UI.IsoFields
{
    // Whole-file mode only. Each elevation is rendered once per component.
    // Finish one entry at a time; never accumulate all four sets of images in RAM.
    public static class IsoBundle
    {
        static readonly string[] Names={"TopX","TopY","BottomX","BottomY"};
        static string Mm(double value){return value.ToString("0.######",CultureInfo.InvariantCulture);}
        public static void Write(Stream stream,IReadOnlyList<IsoFace> faces,IsoScale scale,int opacity,bool labels,
            IProgress<int> progress,CancellationToken cancel)
        {
            WriteAll(stream,faces,Enumerable.Repeat(scale,4).ToArray(),opacity,labels,progress,cancel);
        }
        public static void WriteAll(Stream stream,IReadOnlyList<IsoFace> faces,IsoScale[] scales,int opacity,bool labels,
            IProgress<int> progress,CancellationToken cancel)
        {
            if(scales==null || scales.Length!=4 || scales.Any(s=>s==null))
                throw new InvalidDataException("Нужны шкалы четырёх направлений.");
            cancel.ThrowIfCancellationRequested();
            var groups=faces.GroupBy(f=>f.Z).OrderBy(g=>g.Key).ToArray();
            if(groups.Length==0 || groups.Length>4096)throw new InvalidDataException("Проверьте отметки выгрузки.");
            int done=0,total=4+4*groups.Length;
            var index=new StringBuilder("Z_mm;Elements;Rotated;Unverified;LeftPNG_mm;BottomPNG_mm;WidthPNG_mm;HeightPNG_mm\r\n");
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true))
            {
                for(int i=0;i<groups.Length;i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var g=groups[i];
                    var map=IsoMap.WholeLevel(g.ToArray(),g.Key,cancel);
                    var b=map.Slab;
                    for(int layer=0;layer<Names.Length;layer++)
                    {
                        var scale=scales[layer];
                        if(i==0)
                        {
                            using(var output=zip.CreateEntry("All_"+Names[layer]+".dxf",CompressionLevel.Fastest).Open())
                            using(var text=new StreamWriter(output,Encoding.ASCII,65536))
                                IsoDxf.Write(text,faces,b,map.Registration,layer,scale,cancel);
                            done++;
                        }
                        var frame=IsoRender.Create(map,layer,scale,opacity,labels,0,100,cancel);
                        var name=(i+1).ToString("D2",CultureInfo.InvariantCulture)+"_Z"+g.Key.ToString("0.###",
                            CultureInfo.InvariantCulture)+"_"+Names[layer]+".png";
                        using(var output=zip.CreateEntry(name,CompressionLevel.NoCompression).Open())
                            output.Write(frame.Png,0,frame.Png.Length);
                        if(layer==0)
                        {
                            double left=b.Origin.X+(b.Length-frame.WidthMm)/2;
                            double bottom=b.Origin.Y+(b.Width-frame.HeightMm)/2+frame.OffsetUpMm;
                            index.AppendLine(string.Join(";",new[]{Mm(g.Key),map.Patches.Count.ToString(),
                                map.Rotated.ToString(),map.Unverified.ToString(),Mm(left),Mm(bottom),
                                Mm(frame.WidthMm),Mm(frame.HeightMm)}));
                        }
                        done++;
                        if(progress!=null)progress.Report(100*done/total);
                    }
                }
                cancel.ThrowIfCancellationRequested();
                using(var output=zip.CreateEntry("levels.csv").Open())
                using(var writer=new StreamWriter(output,Encoding.UTF8))writer.Write(index.ToString());
            }
        }
    }
}
