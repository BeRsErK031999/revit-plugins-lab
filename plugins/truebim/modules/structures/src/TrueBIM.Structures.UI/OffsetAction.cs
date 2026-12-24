using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs;

namespace TrueBIM.Structures.UI
{
    public partial class SlabWindow
    {
        CancellationTokenSource offsetJob;
        SlabSettings offsetInput;
        LayoutPlan offsetPlan;
        OffsetSuggestion proposedOffset;
        string offsetProblem;

        bool CanAdjustOffset
        {
            get
            {
                return !busy && !stale && !closed && !pause && comparison==null &&
                    string.IsNullOrEmpty(vm.Blocked) && offsetPlan!=null && vm.Current==offsetPlan;
            }
        }

        void OfferOffset(SlabSettings input,LayoutPlan plan)
        {
            if(!string.IsNullOrEmpty(vm.Blocked) || !OffsetSearch.CanSearch(slab,input,plan))return;
            offsetInput=input;
            offsetPlan=plan;
            offsetProblem=Notice.Text;
            UpdateOffsetButtons();
        }

        void UpdateOffsetButtons()
        {
            if(offsetPlan==null)return;
            bool visible=CanAdjustOffset;
            FindOffset.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            bool pending=offsetJob!=null;
            bool found=proposedOffset!=null;
            DeclineOffset.Visibility=visible && found?Visibility.Visible:Visibility.Collapsed;
            if(problem!=null)
                Jump.Visibility=found || pending?Visibility.Collapsed:Visibility.Visible;
            FindOffset.Content=pending?"Остановить":found?"В предпросмотр":"Найти отступ";
            FindOffset.ToolTip=pending?"Прервать подбор и сохранить исходные параметры.":
                found?"Подставить предложенный отступ по высоте. Запись в модель потребует отдельного подтверждения.":
                "Проверить ближайшие целые значения отступа по высоте с шагом 1 мм. Закреплённые схемы не меняются.";
        }

        void ClearOffset()
        {
            if(offsetJob!=null)offsetJob.Cancel();
            offsetJob=null;
            proposedOffset=null;
            offsetPlan=null;
            offsetInput=null;
            offsetProblem=null;
            FindOffset.Visibility=DeclineOffset.Visibility=Visibility.Collapsed;
        }

        void ResetOffset()
        {
            if(offsetPlan==null)return;
            if(offsetJob!=null)offsetJob.Cancel();
            offsetJob=null;
            proposedOffset=null;
            UpdateOffsetButtons();
            if(CanAdjustOffset)Message(offsetProblem,error);
        }

        void DeclineOffsetClick(object sender,RoutedEventArgs args) { ResetOffset(); }

        async void OffsetClick(object sender,RoutedEventArgs args)
        {
            if(!CanAdjustOffset)return;
            if(offsetJob!=null){ResetOffset();return;}
            if(proposedOffset!=null)
            {
                var choice=proposedOffset;
                var box=fields[choice.Field] as TextBox;
                if(box==null || !box.IsEnabled)return;
                // All setters invalidate the proposal. Changing one field triggers
                // the standard preview rebuild and never calls ApplyRequested.
                ClearOffset();
                if(choice.Field=="Edge.ZInset")EdgePage.IsChecked=true;
                else HolePage.IsChecked=true;
                box.Text=choice.After.ToString("0",CultureInfo.InvariantCulture);
                Inputs.UpdateLayout();
                box.BringIntoView();
                box.Focus();
                return;
            }

            var data=offsetInput;
            var plan=offsetPlan;
            var host=slab;
            var job=offsetJob=new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var token=job.Token;
            UpdateOffsetButtons();
            Message("Подбираю отступ по высоте и проверяю все стержни…",muted);
            try
            {
                var choice=await Task.Run(()=>OffsetSearch.Find(host,data,plan,token),token);
                token.ThrowIfCancellationRequested();
                if(offsetJob!=job || !CanAdjustOffset)return;
                proposedOffset=choice;
                if(choice==null)
                    Message("Подходящий отступ не найден. "+offsetProblem,warning);
                else
                {
                    bool edge=choice.Field=="Edge.ZInset";
                    string scope=edge?"Торцы":"Проёмы с общей схемой";
                    Message(string.Format("{0}. До оси по высоте {1:0.######} → {2:0} мм. Проверьте предложение в предпросмотре.",
                        scope,choice.Before,choice.After),accent);
                }
            }
            catch(OperationCanceledException)
            {
                if(offsetJob==job && CanAdjustOffset)
                    Message("Истекло время подбора. Исходные значения сохранены. "+offsetProblem,warning);
            }
            catch(Exception e)
            {
                if(offsetJob==job && CanAdjustOffset)
                {
                    Report(e);
                    Message("Не удалось подобрать отступ. "+offsetProblem,error);
                }
            }
            finally
            {
                if(offsetJob==job)
                {
                    offsetJob=null;
                    UpdateOffsetButtons();
                }
                job.Dispose();
            }
        }
    }
}
