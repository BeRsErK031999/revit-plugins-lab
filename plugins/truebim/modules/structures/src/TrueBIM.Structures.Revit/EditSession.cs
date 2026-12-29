using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.UI;

namespace TrueBIM.Structures.Revit
{
    // One session per open window. No Document or Element crosses into SlabViewModel.
    internal sealed class EditSession : IExternalEventHandler
    {
        readonly Document document;
        SlabSnapshot slab;
        double?[] covers;
        WriteState state;
        SlabWindow window;
        readonly string op;
        ExternalEvent signal;
        LayoutPlan queued;
        bool closed,reloading,comparingIso;
        internal EditSession(Document document,SlabSnapshot slab,double?[] covers,
                             WriteState state,SlabWindow window,string operation)
        {
            this.document=document; this.slab=slab; this.covers=covers;
            this.state=state; this.window=window; op=operation;
            signal=ExternalEvent.Create(this);
            Attach();
        }
        void Attach()
        {
            window.ApplyRequested+=Queue;
            window.IsoRequested+=QueueIso;
            window.EnableIsoComparison();
            window.ReloadRequested+=Reload;
            window.EnableReload();
            window.Closed+=Cleanup;
        }
        void Detach()
        {
            window.ApplyRequested-=Queue;
            window.IsoRequested-=QueueIso;
            window.ReloadRequested-=Reload;
            window.Closed-=Cleanup;
        }

        internal bool Owns(Document doc) {return document.IsValidObject && document.Equals(doc);}
        internal bool Matches(Element element) {return element is Floor && element.UniqueId==slab.Key;}
        internal void Focus()
        {
            if(window.WindowState==WindowState.Minimized) window.WindowState=WindowState.Normal;
            window.Activate();
        }
        internal void Stop()
        {
            if(closed)return;
            if(window.IsBusy) window.EndWrite("Операция отменена.",true);
            window.Close();
            if(!closed)Cleanup(null,EventArgs.Empty);
        }
        void Cleanup(object sender,EventArgs e)
        {
            if(closed)return;
            closed=true;
            queued=null;
            Detach();
            if(App.Active==this)App.Active=null;
            try {signal.Dispose();}
            catch(Exception ex){Log.Error(op,ex);}
        }
        void Reload()
        {
            if(closed || reloading || queued!=null)return;
            reloading=true;
            try
            {
                if(signal.Raise()==ExternalEventRequest.Accepted)return;
            }
            catch(Exception ex){Log.Error(op,ex);}
            reloading=false;
            window.EndWrite("Завершите команду Revit и нажмите «Перечитать плиту».",true);
        }

        void ReadAgain(UIApplication app)
        {
            SlabWindow next=null;
            try
            {
                if(app.ActiveUIDocument==null || !Owns(app.ActiveUIDocument.Document) || document.IsModifiable ||
                    AtomicUpdate.IsPending)throw new InvalidOperationException("Вернитесь в исходный документ и завершите активную команду.");
                var floor=document.GetElement(slab.Key) as Floor;
                var fresh=SlabReader.Read(floor);
                var protection=SlabReader.Covers(floor);
                var catalog=SlabReader.Types(document);
                var inspected=RebarWriter.Inspect(floor);
                string reason=document.IsReadOnly?"Проект открыт только для чтения.":inspected.BlockReason;
                next=new SlabWindow(fresh,catalog,protection,reason,inspected.OwnedCount,s=>Log.Write(op,s),floor.Id.NumericValue());
                new System.Windows.Interop.WindowInteropHelper(next).Owner=app.MainWindowHandle;
                string summary=next.RestoreFrom(window);
                using(var dialog=new TaskDialog("TrueBIM · КР"))
                {
                    dialog.MainInstruction="Перечитать плиту ID "+floor.Id.NumericValue()+"?";
                    dialog.MainContent=summary+"\nМодель не изменится.";
                    dialog.CommonButtons=TaskDialogCommonButtons.Ok|TaskDialogCommonButtons.Cancel;
                    dialog.DefaultButton=TaskDialogResult.Cancel;
                    if(dialog.Show()!=TaskDialogResult.Ok)
                    {
                        window.EndWrite("Сохранена предыдущая схема. Перед размещением перечитайте плиту.",true);
                        return;
                    }
                }
                if(closed)return;
                var old=window;
                if(old.WindowState==WindowState.Normal)
                {
                    next.WindowStartupLocation=WindowStartupLocation.Manual;
                    next.Left=old.Left;next.Top=old.Top;next.Width=old.Width;next.Height=old.Height;
                }
                next.Show();
                next.RememberInputs(App.Settings.For(document.GetHashCode()));
                Detach();
                window=next;next=null;
                slab=fresh;covers=protection;state=inspected;
                Attach();
                old.EndWrite("Плита перечитана.",true);
                old.Close();
                Focus();
            }
            catch(Exception ex)
            {
                Log.Error(op,ex);
                if(!closed)window.EndWrite("Не удалось обновить плиту. "+ex.Message+" Повторите чтение.",true);
            }
            finally { if(next!=null)next.Close(); }
        }

        void Queue(LayoutPlan plan){Queue(plan,false);}
        void QueueIso(LayoutPlan plan){Queue(plan,true);}
        void Queue(LayoutPlan plan,bool compare)
        {
            if(closed || queued!=null || reloading) return;
            comparingIso=compare;
            queued=plan;
            try
            {
                var response=signal.Raise();
                if(response==ExternalEventRequest.Accepted)return;
                queued=null;
                Log.Write(op,"raise="+response);
                window.EndWrite("Revit не принял запрос. Завершите активную команду и повторите.",false);
            }
            catch(Exception ex)
            {
                queued=null;Log.Error(op,ex);
                window.EndWrite("Revit недоступен. Закройте окно и снова выберите плиту.",true);
            }
        }

        public string GetName(){return "TrueBIM · КР / размещение на плите";}
        static bool Near(double a,double b){return Math.Abs(a-b)<1e-6;}
        static bool Same(PointMm a,PointMm b){return Near(a.X,b.X)&&Near(a.Y,b.Y)&&Near(a.Z,b.Z);}
        static bool Same(RectMm a,RectMm b)
        {
            if(a==null || b==null)return a==b;
            return a.SourceKey==b.SourceKey && Near(a.X0,b.X0)&&Near(a.Y0,b.Y0)&&Near(a.X1,b.X1)&&Near(a.Y1,b.Y1);
        }

        Floor Verify(UIApplication app,LayoutPlan plan)
        {
            if(app.ActiveUIDocument==null || !Owns(app.ActiveUIDocument.Document) || document.IsReadOnly ||
               document.IsModifiable || AtomicUpdate.IsPending || !plan.IsValid || window.Current!=plan)
                throw new InvalidOperationException("Сменился проект, либо документ сейчас недоступен для записи.");
            var floor=document.GetElement(slab.Key) as Floor;
            var now=SlabReader.Read(floor);
            if(now.Name!=slab.Name || !Same(now.Origin,slab.Origin) || !Same(now.AxisX,slab.AxisX) ||
                !Same(now.AxisY,slab.AxisY) || !Near(now.Length,slab.Length) || !Near(now.Width,slab.Width) ||
                !Near(now.Thickness,slab.Thickness) || now.Openings.Count!=slab.Openings.Count ||
                now.IsRectangular!=slab.IsRectangular || now.Outline.Count!=slab.Outline.Count ||
                now.Outline.Where((vertex,i)=>!Same(vertex,slab.Outline[i])).Any() ||
                now.Openings.Where((hole,i)=>!Same(hole,slab.Openings[i])).Any() ||
                !covers.SequenceEqual(SlabReader.Covers(floor)))
                throw new InvalidOperationException("Геометрия, тип или защитный слой плиты изменились.");
            var check=RebarWriter.Inspect(floor);
            if(!string.IsNullOrEmpty(check.BlockReason))throw new InvalidOperationException(check.BlockReason);
            if(check.Fingerprint!=state.Fingerprint || check.ShapeCatalog!=state.ShapeCatalog)
                throw new InvalidOperationException("Изменились арматура или доступные формы.");
            return floor;
        }

        public void Execute(UIApplication app)
        {
            if(reloading)
            {
                reloading=false;
                if(!closed)ReadAgain(app);
                return;
            }
            LayoutPlan plan=queued;
            queued=null;
            if(closed || plan==null) return;
            string result=null;
            try
            {
                var floor=Verify(app,plan);
                if(comparingIso)
                {
                    // Enter the same modal tool in a valid API context. No draft
                    // is cached across documents, windows, reloads or commands.
                    var changed=IsoFields.IsoCommand.OnFloor(app,floor,op,plan,window)==Result.Succeeded;
                    if(!closed)window.EndWrite(changed?"Модель изменилась. Перечитайте плиту перед продолжением.":
                        "Сравнение завершено. Исходная раскладка сохранена.",changed);
                    return;
                }
                var delta=new RebarWriter.Changes(slab,plan,state);
                var changes=RebarWriter.DescribeChanges(delta);
                var hint=string.Join("\n",plan.Warnings);
                if(!string.IsNullOrEmpty(window.CoverWarning))
                    hint=window.CoverWarning+(hint.Length==0?"":"\n"+hint);
                using(var dialog=new TaskDialog("TrueBIM · КР"))
                {
                    dialog.MainInstruction="Подтвердите армирование выбранной плиты";
                    dialog.MainContent=slab.Name+" (ID "+floor.Id.NumericValue()+")\n"+changes+
                        "\nВсе слои, включая скрытые в просмотре, входят в операцию.\n"+hint+
                        "\nПодтвердите, что параметры проверены конструктором.";
                    dialog.CommonButtons=TaskDialogCommonButtons.Ok|TaskDialogCommonButtons.Cancel;
                    dialog.DefaultButton=TaskDialogResult.Cancel;
                    if(dialog.Show()!=TaskDialogResult.Ok)
                    {window.EndWrite("Размещение отменено. Модель не изменена.",false);return;}
                }
                var sw=Stopwatch.StartNew();
                result=RebarWriter.Apply(floor,delta);
                Log.Write(op,"apply_ms="+sw.ElapsedMilliseconds+" commit_ms="+RebarWriter.LastCommitMilliseconds.ToString("F2")+
                    " bars="+plan.Bars.Count);
            }
            catch(Exception ex)
            {
                Log.Error(op,ex);
                if(!closed)window.EndWrite("Операция не подтверждена. "+ex.Message+
                    " Нажмите «Перечитать плиту». Код "+op,true);
                return;
            }
            // Defer event disposal until the callback exits.
            try
            {
                window.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if(closed)return;
                    try
                    {
                        window.EndWrite(result,true);
                        MessageBox.Show(window,result,"TrueBIM · КР",MessageBoxButton.OK,MessageBoxImage.Information);
                        Stop();
                    }
                    catch(Exception ex){Log.Error(op,ex);}
                }));
            }
            catch(Exception ex){Log.Error(op,ex);window.EndWrite(result,true);}
        }
    }
}
