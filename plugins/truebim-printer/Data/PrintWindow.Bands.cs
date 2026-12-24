using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MaxToolsPrint.Revit
{
    internal sealed partial class PrintWindow
    {
        private readonly HashSet<DataGridRow> _bandRows=new HashSet<DataGridRow>();
        private readonly Dictionary<PrintSheetItem,PrintRangeBand> _bands=new Dictionary<PrintSheetItem,PrintRangeBand>();

        private readonly DispatcherTimer _bandTimer=new DispatcherTimer(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(16)};
        private readonly System.Diagnostics.Stopwatch _bandClock=new System.Diagnostics.Stopwatch();
        private double _bandFraction=1;
        private int _bandTicks;
        private void AttachBands(){
            _bandTimer.Tick+=(sender,args)=>{
                if(_closed){_bandTimer.Stop();return;}
                _bandTicks++;
                _bandFraction=PrintMotion.BandProgress(_bandClock.Elapsed.TotalMilliseconds/PrintMotion.SelectionMs);
                foreach(var row in _bandRows.ToArray())
                    if(row.Item is PrintSheetItem item&&_bands.TryGetValue(item,out var band)&&band.Changed)
                    {
                        if(row.Background is DrawingBrush brush&&brush.Drawing is DrawingGroup group&&group.Children.Count>0
                            &&group.Children[0] is GeometryDrawing fill&&fill.Geometry is RectangleGeometry geometry&&!geometry.IsFrozen
                            &&row.ActualWidth>=10&&row.ActualHeight>=10)
                            geometry.Rect=BandBounds(band,row.ActualWidth,row.ActualHeight);
                        else PaintBand(row,true);
                    }
                if(_bandFraction>=1){
                    _bandTimer.Stop();
                    PrintPdfStore.Log("MOTION SELECTION END ticks="+_bandTicks+" elapsedMs="+_bandClock.ElapsedMilliseconds);
                }
            };
            _sheetGrid.LoadingRow+=(s,e)=>{
                var row=e.Row;
                if(_bandRows.Add(row)){
                    row.Loaded+=BandLoaded;
                    row.SizeChanged+=BandSize;
                    row.MouseEnter+=BandHover;
                    row.MouseLeave+=BandHover;
                }
                PaintBand(row,false);
            };
            _sheetGrid.UnloadingRow+=(s,e)=>{
                var row=e.Row;
                _bandRows.Remove(row);
                row.Loaded-=BandLoaded;
                row.SizeChanged-=BandSize;
                row.MouseEnter-=BandHover;
                row.MouseLeave-=BandHover;
                ClearBand(row);
            };
            _sheetGrid.Sorting+=(s,e)=>Dispatcher.BeginInvoke(new Action(()=>RefreshBands(false)),DispatcherPriority.Loaded);
        }
        private void BandLoaded(object sender,RoutedEventArgs e)=>PaintBand((DataGridRow)sender,false);
        private void BandSize(object sender,SizeChangedEventArgs e)=>PaintBand((DataGridRow)sender,false);
        private void BandHover(object sender,System.Windows.Input.MouseEventArgs e){
            var row=(DataGridRow)sender;
            if(row.Background is DrawingBrush brush && brush.Drawing is DrawingGroup group && group.Children[0] is GeometryDrawing fill && !fill.IsFrozen){
                fill.Brush=BrushFromHex(row.IsMouseOver?"#D6E9FF":"#E5F2FF");return;
            }
            PaintBand(row,false);
        }
        private void RefreshBands(bool animate,bool backwards=false){
            var rows=VisibleSheets();
            var parts=PrintRangeBand.Build(rows,x=>x.Tom,x=>x.IsSelected,x=>_bands.ContainsKey(x),backwards);
            _bands.Clear();
            for(int i=0;i<rows.Count;i++)if(parts[i]!=null)_bands[rows[i]]=parts[i];
            if(animate)PrintPdfStore.Log("MOTION SELECTION ms="+PrintMotion.SelectionMs+" realizedRows="+_bandRows.Count+" changed="+_bands.Values.Count(x=>x.Changed));
            _bandTimer.Stop();
            bool move=animate&&_bands.Values.Any(x=>x.Changed);
            _bandFraction=move?0:1;
            foreach(var row in _bandRows.ToArray())PaintBand(row,animate);
            if(move){_bandTicks=0;_bandClock.Restart();_bandTimer.Start();}
        }
        private static Border BandFrame(DataGridRow row){
            var frame=row.Template?.FindName("DGR_Border",row) as Border;
            return frame??(VisualTreeHelper.GetChildrenCount(row)>0?VisualTreeHelper.GetChild(row,0) as Border:null);
        }
        private static void ClearBand(DataGridRow row){
            row.ClearValue(Control.BackgroundProperty);
            row.ClearValue(Control.BorderThicknessProperty);
            row.ClearValue(Control.BorderBrushProperty);
            var frame=BandFrame(row);
            if(frame!=null)frame.CornerRadius=new CornerRadius(7);
        }
        private Rect BandBounds(PrintRangeBand band,double w,double h){
            Rect Slice(int first,int last)=>new Rect(1.5,(first-band.Index)*h+0.75,w-3,(last-first+1)*h-1.5);
            var target=Slice(band.First,band.Last);
            if(band.Changed&&_bandFraction<1){
                var from=Slice(band.Start,band.End);
                target=new Rect(target.X,from.Y+(target.Y-from.Y)*_bandFraction,target.Width,
                    from.Height+(target.Height-from.Height)*_bandFraction);
            }
            return target;
        }
        private void PaintBand(DataGridRow row,bool animate){
            if(!(row.Item is PrintSheetItem item)||!_bands.TryGetValue(item,out var band)){
                ClearBand(row);return;
            }
            var frame=BandFrame(row);
            if(frame==null||row.ActualWidth<10||row.ActualHeight<10)return;
            frame.CornerRadius=new CornerRadius(0);
            row.BorderThickness=new Thickness(0);
            row.BorderBrush=Brushes.Transparent;
            double w=row.ActualWidth,h=row.ActualHeight;
            var bounds=new Rect(0,0,w,h);
            var drawing=new DrawingGroup{ClipGeometry=new RectangleGeometry(bounds)};
            // Each rendered row shows its slice of the same expanding rounded rectangle.
            var target=BandBounds(band,w,h);
            var shape=new RectangleGeometry(target,8,8);
            drawing.Children.Add(new GeometryDrawing(BrushFromHex(row.IsMouseOver?"#D6E9FF":"#E5F2FF"),
                new Pen(BrushFromHex("#79A6D3"),1),shape));
            if(band.Index>band.First){
                var separator=new DrawingGroup{ClipGeometry=shape};
                separator.Children.Add(new GeometryDrawing(null,new Pen(BrushFromHex("#C7DDEF"),1),
                    new LineGeometry(new Point(12,0.5),new Point(w-12,0.5))));
                drawing.Children.Add(separator);
            }
            // Pin the viewport to the row, including when the moving band only covers part of it.
            var brush=new DrawingBrush(drawing){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=bounds,
                ViewportUnits=BrushMappingMode.Absolute,Viewport=bounds,Stretch=Stretch.Fill};
            if(!band.Changed||_bandFraction>=1)brush.Freeze();
            row.Background=brush;
        }
    }
}
