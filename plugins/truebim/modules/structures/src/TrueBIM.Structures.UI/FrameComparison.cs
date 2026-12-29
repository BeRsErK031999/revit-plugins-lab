using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs;

namespace TrueBIM.Structures.UI
{
    public partial class SlabWindow
    {
        Expander comparePanel;
        ListBox candidateTypes;
        Button compareButton, useType;
        TextBlock comparisonResult;
        CancellationTokenSource comparison;
        BarTypeSpec suggestion;

        void BuildComparison(Panel parent)
        {
            var content=new StackPanel();
            comparePanel=new Expander { Header="Подбор по расходу и порог размера", Content=content,
                Foreground=Ink("Primary"), Margin=new Thickness(0,4,0,3) };
            RegisterName("ComparisonPanel",comparePanel);
            parent.Children.Add(comparePanel);
            Pair(content,HintLabel("Пропустить меньше, мм",
                "Порог применяется к проёмам без закреплённой схемы. Если обе стороны короче указанного значения, сетки обрезаются без компенсации. Пустое поле отключает порог."),
                Number("Frame.SkipBelow","Если обе стороны меньше порога, проём останется без обрамления. Пустое поле отключает порог."));
            content.Children.Add(Caption("Порог действует на свободные проёмы, если обе стороны меньше указанного размера. Фон обрезается всегда."));
            var allowed=HintLabel("Типы для сравнения",
                "Отметьте взаимозаменяемые типы одного класса стали. Плагин сравнит расход для всех проёмов без закреплённой схемы. Чтобы применить результат, нажмите «В предпросмотр».");
            allowed.Margin=new Thickness(0,8,0,0);
            content.Children.Add(allowed);
            candidateTypes=new ListBox { ItemsSource=typeOptions, SelectionMode=SelectionMode.Multiple,
                MaxHeight=112, Margin=new Thickness(0,5,0,5) };
            HelpMark.Describe(candidateTypes,allowed.Help);
            AutomationProperties.SetName(candidateTypes,allowed.Text);
            RegisterName("AllowedTypes",candidateTypes);
            candidateTypes.SelectionChanged+=delegate { ResetOffset(); CancelComparison(); };
            content.Children.Add(candidateTypes);
            compareButton=new Button { Content="Сравнить типы" };
            useType=new Button { Content="В предпросмотр", IsEnabled=false };
            RegisterName("CompareTypes",compareButton);
            RegisterName("UseType",useType);
            compareButton.Click+=delegate { if(comparison==null) CompareTypesAsync(); else CancelComparison(); };
            useType.Click+=delegate {
                if(suggestion==null || busy || stale || closed)return;
                ((ComboBox)fields["Frame.Type"]).SelectedIndex=types.IndexOf(suggestion);
            };
            Row(content,new[]{1.0,1.0},compareButton,useType);
            comparisonResult=Caption("");
            content.Children.Add(comparisonResult);
        }

        void CancelComparison()
        {
            if(compareButton==null)return;
            if(comparison!=null)
            {
                comparison.Cancel();
                comparison=null;
                ApplyButton.IsEnabled=vm.CanWrite && !busy && !stale && !closed;
            }
            suggestion=null;
            useType.IsEnabled=false;
            comparisonResult.Text="";
            compareButton.Content="Сравнить типы";
            UpdateOffsetButtons();
        }

        async void CompareTypesAsync()
        {
            if(busy || stale || closed)return;
            ResetOffset();
            CancelComparison();
            var job=comparison=new CancellationTokenSource();
            UpdateOffsetButtons();
            try
            {
                var options=types.Where((t,i)=>candidateTypes.SelectedItems.Contains(typeOptions[i])).ToArray();
                if(options.Length==0) { comparisonResult.Text="Отметьте допустимые типы арматуры.";return; }
                if(options.Any(t=>typeIndices[Profile.Describe(t)]<0))
                { comparisonResult.Text="Есть неоднозначные имена типов. Исключите их из сравнения.";return; }
                var input=ReadSettings(options[0]);
                if(input.Overrides!=null && input.Overrides.Count==slab.Openings.Count)
                { comparisonResult.Text="Все проёмы закреплены или меньше порога.";return; }
                compareButton.Content="Остановить";
                comparisonResult.Text="Проверяю раскладки…";
                ApplyButton.IsEnabled=false;
                var best=await Task.Run(()=>OpeningCompensation.Compare(slab,input,options,job.Token),job.Token);
                if(comparison!=job || closed || stale)return;
                suggestion=best;
                useType.IsEnabled=best!=null;
                comparisonResult.Text=best==null?"Ни одна раскладка не прошла проверку. Сверьте размеры и отступы.":
                    "Минимальный объём среди прошедших проверку — "+Profile.Describe(best)+". Сверьте класс стали.";
            }
            catch(OperationCanceledException) { }
            catch(FormatException e) { Mark(e.Message,true); }
            catch(Exception e)
            {
                Report(e);
                if(comparison==job)comparisonResult.Text="Не удалось сравнить типы. Проверьте параметры.";
            }
            finally
            {
                if(comparison==job)
                {
                    compareButton.Content="Сравнить типы";
                    comparison=null;
                    UpdateOffsetButtons();
                    ApplyButton.IsEnabled=vm.CanWrite && !busy && !stale && !closed;
                }
                job.Dispose();
            }
        }
    }
}
