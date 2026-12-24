using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.UI.IsoFields
{
    public partial class IsoDxfView
    {
        readonly TextBox[] placeFields;
        int picking=-1;
        readonly PointMm[] anchors=new PointMm[6];
        int marked;

        void ClearInputs()
        {
            foreach(var input in placeFields)input.Clear();
            HideMarkers();
        }
        async void SourceChanged(object sender,SelectionChangedEventArgs e)
        {
            if(!active)return;
            bool repaint=picking>=0;
            EndPick();ClearInputs();ShowFilters();
            if(repaint)await Refresh();
        }
        int Target(int k){return data[2]!=null?2:1-k;}
        void ShowFilters()
        {
            int k=SourceFile.SelectedIndex;
            if(k<0 || sources[k]==null)return;
            binding=true;
            try
            {
                var file=sources[k];var setup=file.Setup;
                FloorLevel.ItemsSource=file.LevelLabels;
                FloorLevel.SelectedIndex=setup.Level.HasValue?Array.IndexOf(file.Levels,setup.Level.Value)+1:0;
                DrawingLayer.ItemsSource=file.LayerLabels;
                DrawingLayer.SelectedIndex=setup.Layer==null?0:Array.FindIndex(file.Layers,
                    layer=>string.Equals(layer,setup.Layer,StringComparison.OrdinalIgnoreCase))+1;
                Direction.SelectedIndex=setup.Direction+1;
                for(int i=0;i<4;i++)((ComboBoxItem)Direction.Items[i+1]).IsEnabled=file.Known[i];
                Direction.IsEnabled=file.Known.Any(v=>v);
                TransformStatus.Text=setup.Aligned?
                    string.Format("Поворот {0:0.###}° · сдвиг в мм\nX {1:0.###}    Y {2:0.###}    Z {3:0.###}",
                        Math.Atan2(setup.Sin,setup.Cos)*180/Math.PI,setup.Dx,setup.Dy,setup.Dz):
                    "Без преобразования координат";
                ResetPoints.IsEnabled=setup.Aligned;
                TargetCaption.Text=Target(k)==2?"На карте":(k==0?"Второй DXF":"Первый DXF");
                bool hasTarget=data[Target(k)]!=null;
                Pick.IsEnabled=hasTarget;
                Guide.Text=(hasTarget?"Укажите одинаковые углы по очереди или введите координаты. ":
                    "Для выбора мышью откройте второй файл или контур плиты. ")+
                    "Формат в мм — X; Y; Z. Две пары задают поворот и сдвиг, третья проверяет совпадение.";
            }
            finally{binding=false;}
        }

        async void FilterChanged(object sender,SelectionChangedEventArgs e)
        {
            if(!active || binding || SourceFile.SelectedIndex<0)return;
            var input=sources[SourceFile.SelectedIndex];
            if(input==null)return;
            var setup=input.Setup.Copy();
            setup.Layer=DrawingLayer.SelectedIndex>0?input.Layers[DrawingLayer.SelectedIndex-1]:null;
            setup.Level=FloorLevel.SelectedIndex>0?(double?)input.Levels[FloorLevel.SelectedIndex-1]:null;
            setup.Direction=Direction.SelectedIndex-1;
            await ChangeSetup(setup,true);
        }
        async void ClearFilter(object sender,RoutedEventArgs e)
        {
            var setup=sources[SourceFile.SelectedIndex].Setup.Copy();
            setup.Direction=-1;setup.Layer=null;setup.Level=null;
            await ChangeSetup(setup,true);
        }

        async Task<bool> ChangeSetup(IsoDxfSetup setup,bool clear)
        {
            if(!active)return false;
            int k=SourceFile.SelectedIndex;
            string failure=null;
            Busy(true);EndPick();
            Status.Text="Сопоставляю отрезки…";
            try
            {
                await Install(k,sources[k].With(setup),life.Token);
                if(clear)ClearInputs();
            }
            catch(Exception ex)
            {
                if(life.IsCancellationRequested)return false;
                failure=ex.Message+" Прежний выбор сохранён.";
                ShowFilters();
            }
            finally{if(!life.IsCancellationRequested)Busy(false);}
            await Refresh();
            if(failure!=null)Status.Text=failure;
            return failure==null;
        }
        async void ResetRegistration(object sender,RoutedEventArgs e)
        {
            var setup=sources[SourceFile.SelectedIndex].Setup.Copy();
            setup.Reset();
            await ChangeSetup(setup,true);
        }
        async void PairsChanged(object sender,RoutedEventArgs e)
        {
            if(From3==null)return;
            From3.Visibility=To3.Visibility=UseThird.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            if(picking>=0){EndPick();await Refresh();}
        }
        void EndPick()
        {
            if(picking>=0)HideMarkers();
            picking=-1;Pick.Content="Указать на чертеже";Canvas.Cursor=null;
            MouseHint.Text="Колесо — масштаб. Перетаскивание — сдвиг.";
            Availability();
        }
        int PickSource()
        {
            int k=SourceFile.SelectedIndex;
            return picking%2==0?k:Target(k);
        }
        void Hint()
        {
            int index=PickSource();
            MouseHint.Text="Пара "+(picking/2+1)+" · выберите вершину ("+
                (index==2?"карта":index==0?"первый DXF":"второй DXF")+"). Средняя кнопка — сдвиг.";
            placeFields[picking].BringIntoView();
        }
        async void TogglePick(object sender,RoutedEventArgs e)
        {
            if(picking>=0){EndPick();await Refresh();return;}
            int index=SourceFile.SelectedIndex;
            foreach(int k in new[]{index,Target(index)})
            {
                if(k==2 || sources[k].Setup.Level.HasValue || sources[k].Levels.Length<2)continue;
                SourceFile.SelectedIndex=k;
                FloorLevel.BringIntoView();
                Status.Text="Для привязки мышью выберите одну отметку в каждом DXF.";
                return;
            }
            Mode.SelectedIndex=0;
            OnlyDifferences.IsChecked=false;
            ClearInputs();
            picking=0;Availability();
            Pick.Content="Отменить выбор";
            Canvas.Cursor=Cursors.Cross;
            Hint();
            await Refresh();
        }
        static string Mm(double value){return value.ToString("0.######",CultureInfo.InvariantCulture);}
        async Task AcceptPoint(int index,PointMm position)
        {
            anchors[picking]=position;
            var p=picking%2==0?sources[index].Setup.Unproject(position):position;
            placeFields[picking].Text=Mm(p.X)+"; "+Mm(p.Y)+"; "+Mm(p.Z);
            picking++;
            if(picking<(UseThird.IsChecked==true?6:4))
            {
                Hint();await Refresh();
                return;
            }
            EndPick();
            await AlignFromText();
        }
        static double Number(string s)
        {
            double d;
            if(!double.TryParse(s.Trim().Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out d)
                || !(Math.Abs(d)<=1e10))throw new InvalidDataException("Проверьте координаты в мм.");
            return d;
        }
        PointMm ParsePoint(int i,int file)
        {
            string[] xyz=placeFields[i].Text.Split(new[]{';'},StringSplitOptions.None);
            if(xyz.Length!=2 && xyz.Length!=3)throw new InvalidDataException(
                "Пара "+(i/2+1)+" — укажите X; Y; Z в мм через точку с запятой.");
            double? z=null;
            if(xyz.Length==3)z=Number(xyz[2]);
            else if(file==2)z=data[2].Anchors[0].Z;
            else if(sources[file]!=null)
            {
                var f=sources[file];
                z=f.Setup.Level;
                if(z==null && f.Levels.Length==1)z=f.Levels[0];
                if(i%2==1)z+=f.Setup.Dz;
            }
            if(!z.HasValue)throw new InvalidDataException("Для этой точки введите Z явно или выберите одну отметку DXF.");
            return new PointMm(Number(xyz[0]),Number(xyz[1]),z.Value);
        }
        async void BindPoints(object sender,RoutedEventArgs e){await AlignFromText();}
        async Task AlignFromText()
        {
            int k=SourceFile.SelectedIndex;
            EndPick();
            string problem=null;
            try
            {
                var setup=sources[k].Setup.Copy();
                int n=UseThird.IsChecked==true?3:2;
                var source=new PointMm[n];var target=new PointMm[n];
                for(int i=0;i<n;i++)
                {
                    source[i]=ParsePoint(i*2,k);
                    target[i]=ParsePoint(i*2+1,Target(k));
                }
                double error=setup.Align(source,target);
                if(await ChangeSetup(setup,false))
                {
                    if(!life.IsCancellationRequested && sources[k].Setup==setup && SourceFile.SelectedIndex==k)
                    {
                        for(int i=0;i<n;i++)anchors[2*i+1]=target[i];
                        marked=n;ShowMarkers();
                    }
                    Status.Text=string.Format("Совмещено без растяжения. Пар точек — {0}. Наибольшее отклонение — {1:0.###} мм.",n,error);
                }
            }
            catch(Exception ex)
            {
                problem=ex.Message;
            }
            if(problem!=null && !life.IsCancellationRequested)
            {
                await Refresh();
                Status.Text=problem;
            }
        }
    }
}
