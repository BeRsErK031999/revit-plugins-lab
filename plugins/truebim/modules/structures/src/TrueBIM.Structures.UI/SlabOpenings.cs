using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs;

namespace TrueBIM.Structures.UI
{
    public partial class SlabWindow
    {
        LayoutPlan lastValid;
        StackPanel manualRows;
        Expander pierEditor;
        TextBlock pierNote;

        // The only communication with the model is through EditSession's
        // ExternalEvent. Invalidate the write revision before raising it.
        public event Action ReloadRequested;
        public void EnableReload()
        {
            ReloadHost.Visibility=Visibility.Visible;
            ReloadHost.Click+=RequestReload;
        }

        void RequestReload(object sender,RoutedEventArgs args)
        {
            if(closed || busy || ReloadRequested==null)return;
            if(measuredToAxis && (!SurfaceValue().HasValue || SurfaceValue()<0))
            {
                Message("Перед чтением уточните размер сбоку и модельный диаметр.",warning);
                return;
            }
            ClearOffset();CancelComparison();progress.Stop();vm.Invalidate();
            ApplyButton.IsEnabled=Inputs.IsEnabled=Profiles.IsEnabled=Dismiss.IsEnabled=ReloadHost.IsEnabled=false;
            busy=true;
            ClearTotals();ShowDiagnostic(null);
            Message("Перечитываю грани, проёмы и типы из модели…",muted);
            try {ReloadRequested();}
            catch(Exception e){Report(e); EndWrite("Повторите чтение плиты после завершения команды Revit.",true);}
        }

        // The Revit event handler confirms this summary before switching windows.
        // The old layout and its write state are never reused in the new one.
        public string RestoreFrom(SlabWindow source)
        {
            if(source.slab.Key!=slab.Key)throw new InvalidOperationException("Сменилась выбранная плита.");
            var profile=source.Values();
            // Newly available openings should retain model defaults when the
            // previous snapshot had no opening settings.
            if(!profile.ContainsKey("OpeningCover") && fields.ContainsKey("OpeningCover"))
                profile["OpeningCover"]=Box("OpeningCover").Text;
            SetValues(profile);
            modelDefaults.UnionWith(source.modelDefaults);
            if(source.slab.Openings.Count==0 && slab.Openings.Count>0)
            {
                linked.Add("Frame.Offset");
                linked.Add("Frame.ZInset");
            }
            var dropped=new List<int>();
            int matched=0;
            for(int i=0;i<source.slab.Openings.Count;i++)
            {
                int j=OpeningIdentity.Match(source.slab,i,slab);
                if(j>=0)matched++;
                FrameSpec f;
                if(!source.custom.TryGetValue(i,out f))continue;
                if(j<0){dropped.Add(i+1);continue;}
                var type=f.Type==null?null:types.FirstOrDefault(t=>t.Key==f.Type.Key && t.Version==f.Type.Version &&
                    t.Diameter==f.Type.Diameter && t.BendDiameter==f.Type.BendDiameter &&
                    t.NominalDiameter==f.Type.NominalDiameter);
                if(f.Type!=null && type==null){dropped.Add(i+1);continue;}
                custom.Add(j,new FrameSpec(f.Mode,type,f.Offset,f.Extension,f.Step,f.ZInset,f.Sides.ToArray(),f.FollowMesh));
            }
            if(source.openingPicker!=null && openingPicker!=null)
            {
                int active=OpeningIdentity.Match(source.slab,source.openingPicker.SelectedIndex,slab);
                if(active>=0)openingPicker.SelectedIndex=active;
            }
            if(source.HolePage.IsChecked==true && openingPicker!=null)HolePage.IsChecked=true;
            if(source.EdgePage.IsChecked==true)EdgePage.IsChecked=true;
            UpdateAssignment();
            Refresh();
            return string.Format("Проёмов {0} → {1}. Совпали по положению и геометрии {2}. Новых или изменённых {3}. Удалённых или изменённых {4}.\nПеренесено назначений {5} из {6}.",
                source.slab.Openings.Count,slab.Openings.Count,matched,slab.Openings.Count-matched,
                source.slab.Openings.Count-matched,custom.Count,source.custom.Count)+
                (dropped.Count==0?"":"\nНельзя однозначно восстановить старые назначения №"+string.Join(", ",dropped)+
                    ". Эти настройки не перенесутся. Подтвердите переход и проверьте общую схему.")+
                (!source.modelCover.SequenceEqual(modelCover)?"\nВ модели изменились защитные слои. Поля оставлены по предыдущей схеме. Проверьте их.":"");
        }

        void BuildRowEditor(StackPanel target)
        {
            manualRows=new StackPanel();
            target.Children.Add(manualRows);
            Divider(manualRows);
            manualRows.Children.Add(Caption("Прямые стержни сверху и снизу. Первый ряд задаётся размером до оси, остальные — шагом от проёма."));
            var widths=new[]{1.0,1.0,1.2};
            var headers=new FrameworkElement[]{Caption("Сторона"),
                HintLabel("Рядов","Количество на каждой грани плиты. Пустое поле оставляет один ряд. Для подбора по площади используйте «Компенсация»."),
                HintLabel("Шаг, мм","Расстояние между осями прямых стержней. Обязательно, если рядов больше одного.")};
            Row(manualRows,widths,headers);
            for(int i=0;i<4;i++)
            {
                string key="Frame.Side"+i;
                InputRow(manualRows,widths,headers,Caption(SideLabels[i]),
                    Number(key+".Rows",SideLabels[i]+". Рядов на каждой грани",1),
                    Number(key+".Pitch",SideLabels[i]+". Межосевой шаг, мм"));
            }
        }

        void BuildPierEditor()
        {
            var panel=new StackPanel();
            pierNote=Caption("");OpeningFields.Children.Add(pierNote);
            pierEditor=new Expander{Header="Соседние проёмы и перемычки",Content=panel,
                Foreground=accent,Margin=new Thickness(0,8,0,8)};
            OpeningFields.Children.Add(pierEditor);
            Pair(panel,HintLabel("Порог ширины, мм","Проектный порог. Ниже этого значения для обоих проёмов нужны индивидуальные схемы. Пусто — без порога. Площадь отверстия здесь не учитывается."),
                Number("Pier.Limit","Граница ширины перемычки, мм"));
            Pair(panel,HintLabel("Мин. просвет, мм","Требуемый проектом просвет между обрамлениями разных проёмов. Пустое поле проверяет только геометрические пересечения."),
                Number("Pier.Gap","Просвет между обрамлениями, мм"));
            const string mergeHelp="Только для одобренной конструктором единой детали. Допускаются перекрывающиеся прямые стержни с одной осью, одинаковыми типом, высотой и стороной. Компенсация по As исключена.";
            var check=Register("Pier.Combine",new CheckBox{Content="Общие прямые для проёмов",Background=accent},mergeHelp);
            check.Click+=delegate {Changed(false);};
            panel.Children.Add(WithHelp(check,"Объединение",mergeHelp));
            Pair(panel,HintLabel("Анкеровка, мм","Укажите согласованный минимальный выпуск за угол для каждой исходной детали. Нормативную длину плагин не назначает."),
                Number("Pier.Anchor","Мин. выпуск за угол, мм"));
            Pair(panel,HintLabel("Макс. длина, мм","Ограничение для общей детали по проекту и поставке. При превышении автоматической резки нет."),
                Number("Pier.Maximum","Максимальная длина объединённой детали, мм"));
            panel.Children.Add(Caption("Объединение меняет расход. Если требуется специальный каркас, оставьте узел на согласование и не размещайте эту схему."));
            ShowPier();
        }

        void ShowPier()
        {
            if(pierNote==null || openingPicker.SelectedIndex<0)return;
            int id=openingPicker.SelectedIndex;
            var near=new List<Tuple<double,int>>();
            for(int i=0;i<slab.Openings.Count;i++)
            {
                if(i==id)continue;
                var width=OpeningIdentity.Pier(slab.Openings[id],slab.Openings[i]);
                if(width.HasValue)near.Add(Tuple.Create(width.Value,i));
            }
            var ordered=near.OrderBy(pair=>pair.Item1).ToList();
            double? limit=Value("Pier.Limit");
            var list=ordered.Select(p=>"№"+(p.Item2+1)+" · "+Mm(p.Item1)+" мм"+
                (p.Item1+1e-6<limit?" (узкая)":"")).ToArray();
            pierNote.Text=list.Length>0?"До соседей   "+string.Join("    ",list.Take(2)):"Нет встречных граней соседних проёмов.";
            pierNote.ToolTip=list.Length==0?null:string.Join("\n",list);
        }

        OpeningPolicy PierRules()
        {
            if(pierEditor==null)return null;
            bool merge=On("Pier.Combine");
            return new OpeningPolicy(OptionalValue("Pier.Limit"),OptionalValue("Pier.Gap")??0,merge,
                merge?OptionalValue("Pier.Anchor"):null,merge?OptionalValue("Pier.Maximum"):null);
        }

        void ShowDiagnostic(LayoutPlan invalid)
        {
            var data=invalid==null?null:invalid.Diagnostic;
            bool fresh=data!=null && data.Sketch.Count>0;
            Surface.ShowPlan(slab,fresh?invalid:lastValid,data,!fresh && lastValid!=null);
            LocateIssue.Visibility=data!=null && (data.Location.HasValue || data.Opening>=0 ||
                data.Other>=0 || data.First!=null)?Visibility.Visible:Visibility.Collapsed;
            if(fresh || lastValid!=null)PickInfo.Text=fresh?
                "Диагностика · показана часть расчёта. Исправьте ошибку перед размещением.":
                "Предыдущая схема устарела. Стержни и ведомость недоступны для записи.";
        }
    }
}
