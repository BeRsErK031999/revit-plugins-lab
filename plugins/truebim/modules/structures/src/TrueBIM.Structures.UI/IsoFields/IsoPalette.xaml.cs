using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.UI.IsoFields
{
    public partial class IsoPalette : Window
    {
        readonly TextBox[] d=new TextBox[6],p=new TextBox[6],rgb=new TextBox[7];
        readonly TextBlock[] labels=new TextBlock[7],areas=new TextBlock[7];
        readonly Button[] swatch=new Button[7];
        readonly string manual;
        readonly IsoScale original;
        bool active;
        public IsoLayerScale Result { get; private set; }
        public bool All {get{return CopyAll.IsChecked==true;}}

        public IsoPalette(int index,IsoLayerScale layer,double peak)
        {
            InitializeComponent();
            Heading.Text=IsoFace.Labels[index]+"    /    Шкала As";
            manual=layer.BySteel?"":layer.Steps;
            original=layer.Scale(peak);
            SteelMode.IsChecked=layer.BySteel;
            Rows.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            double[] defaults={10,8,10,12,14,16};
            for(int i=0;i<7;i++)
            {
                Rows.RowDefinitions.Add(new RowDefinition {Height=new GridLength(43)});
                labels[i]=Add(new TextBlock(),i,0);
                if(i<6)
                {
                    d[i]=Input((layer.BySteel?layer.Diameters[i]:defaults[i]).ToString("R"),i,1);
                    p[i]=Input((layer.BySteel?layer.Pitches[i]:200).ToString("R"),i,2);
                }
                areas[i]=Add(new TextBlock{FontWeight=FontWeights.SemiBold},i,3);
                rgb[i]=Input("#"+layer.Colors[i].ToString("X6"),i,4);
                swatch[i]=Add(new Button {Padding=new Thickness(0),Width=28,Height=28,MinHeight=0,Tag=i,
                    ToolTip="Нажмите для выбора цвета"},i,5);
                swatch[i].Click+=Pick;
            }
            active=true;Preview(null,null);
        }

        T Add<T>(T item,int row,int column) where T:FrameworkElement
        {
            item.VerticalAlignment=VerticalAlignment.Center;
            item.Margin=new Thickness(0,0,5,0);
            Grid.SetRow(item,row+1);Grid.SetColumn(item,column);
            Rows.Children.Add(item);return item;
        }
        TextBox Input(string value,int row,int column)
        {
            var input=Add(new TextBox{Text=value,MaxLength=32},row,column);
            input.TextChanged+=Preview;
            return input;
        }
        static Brush Rgb(int v)
        {
            return new SolidColorBrush(Color.FromRgb((byte)(v>>16),(byte)(v>>8),(byte)v));
        }
        void Pick(object sender,RoutedEventArgs e)
        {
            var button=(Button)sender;int row=(int)button.Tag;
            var menu=new ContextMenu{PlacementTarget=button};
            foreach(int c in IsoScale.Colors.Concat(new[]{0x4084F3,0x195FAD,0x0C8A6F,0x7C55DE,0xD22F8F,0xAD3621,0xF59823}))
            {
                var item=new MenuItem{Header="#"+c.ToString("X6"),Icon=new Border{Background=Rgb(c),Width=16,Height=16}};
                item.Click+=delegate{rgb[row].Text=item.Header.ToString();};
                menu.Items.Add(item);
            }
            menu.IsOpen=true;
        }
        void Reset(object sender,RoutedEventArgs e)
        {
            for(int i=0;i<7;i++)rgb[i].Text="#"+IsoScale.Colors[i].ToString("X6");
        }
        void Preview(object sender,RoutedEventArgs e)
        {
            if(!active)return;
            Result=null;Error.Text="";
            bool bySteel=SteelMode.IsChecked==true;
            ModeHint.Text=bySteel?"Номинальные Ø и шаги в мм. Значения для примера. Каждая добавка считается от фона. Строки будут отсортированы по площади.":
                (manual==""?"Автоматические границы зависят от максимума поля.":"Границы из поля ручного ввода.")+" Здесь можно изменить цвета.";
            try
            {
                for(int i=0;i<7;i++)
                {
                    labels[i].Text=i==6?"Выше шкалы":!bySteel?"Диапазон "+(i+1):i==0?"Фон":"Фон + доб. "+i;
                    areas[i].Text="—";
                    if(i!=6)d[i].Visibility=p[i].Visibility=bySteel?Visibility.Visible:Visibility.Hidden;
                    try{swatch[i].Background=Rgb(IsoProfile.Color(rgb[i].Text));}
                    catch(InvalidDataException){swatch[i].Background=Brushes.Transparent;}
                }
                var colors=rgb.Select(b=>IsoProfile.Color(b.Text)).ToArray();
                var sizes=bySteel?d.Select(b=>IsoCsv.Number(b.Text)).ToArray():null;
                var steps=bySteel?p.Select(b=>IsoCsv.Number(b.Text)).ToArray():null;
                double max=0;
                for(int i=0;i<6;i++)
                {
                    double a=bySteel?IsoLayerScale.Area(sizes[i],steps[i])+(i>0?IsoLayerScale.Area(sizes[0],steps[0]):0):original.Limits[i];
                    max=Math.Max(a,max);
                    areas[i].Text=a.ToString("0.00");
                    areas[i].ToolTip=a.ToString("R");
                }
                areas[6].Text="> "+max.ToString("0.00");
                Result=new IsoLayerScale(bySteel?"":manual,colors,sizes,steps);
            }
            catch(InvalidDataException ex){Error.Text=ex.Message;}
        }
        void Apply(object sender,RoutedEventArgs e)
        {
            Preview(null,null);
            if(Result!=null)DialogResult=true;
        }
    }
}
