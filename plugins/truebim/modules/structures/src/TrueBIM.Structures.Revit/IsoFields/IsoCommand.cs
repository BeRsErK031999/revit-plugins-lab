using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using TrueBIM.Structures.Slabs.IsoFields;
using TrueBIM.Structures.UI.IsoFields;

namespace TrueBIM.Structures.Revit.IsoFields
{
    [Transaction(TransactionMode.Manual)]
    public sealed class IsoCommand : IExternalCommand
    {
        const string Title="TrueBIM · КР · Изополя ЛИРА";
        public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)
        {
            string operation=Guid.NewGuid().ToString("N").Substring(0,12);
            try
            {
                var app=data.Application;
                var ui=app.ActiveUIDocument;
                if(ui==null || ui.Document.IsFamilyDocument || ui.Document.IsLinked)
                    return Explain("Откройте проект с несущей плитой.");
                if(AtomicUpdate.IsPending || App.Active!=null)
                    return Explain("Завершите текущую операцию и закройте окно армирования плиты.");
                var doc=ui.Document;
                var ids=ui.Selection.GetElementIds();
                if(ids.Count>0 && doc.GetElement(ids.First()) is Wall)
                    return WallIsoCommand.Show(app,ids);
                if(ids.Count>1)return Explain("Выберите одну плиту или группу из одних стен.");
                if(ids.Count==0)
                {
                    using(var choice=new TaskDialog(Title){MainInstruction="Как открыть изополя?",
                        CommonButtons=TaskDialogCommonButtons.Cancel})
                    {
                        choice.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,"Выбрать плиту Revit",
                            "Совместить поля с контуром, поместить на план или подобрать сетки.");
                        choice.AddCommandLink(TaskDialogCommandLinkId.CommandLink2,"Открыть весь расчёт",
                            "Просмотреть отметки и выгрузить PNG, CSV или пространственный DXF в осях ЛИРА.");
                        choice.AddCommandLink(TaskDialogCommandLinkId.CommandLink3,"Совместить со стенами Revit",
                            "Выбрать стены, сверить ASP по отчёту CSV и открыть 3D-предпросмотр на гранях.");
                        var resultMode=choice.Show();
                        if(resultMode==TaskDialogResult.CommandLink3)return WallIsoCommand.Pick(app);
                        if(resultMode==TaskDialogResult.CommandLink2)
                        {
                            var explorer=new IsoWindow();
                            new WindowInteropHelper(explorer).Owner=app.MainWindowHandle;
                            explorer.ShowDialog();
                            return Result.Succeeded;
                        }
                        if(resultMode!=TaskDialogResult.CommandLink1)return Result.Cancelled;
                    }
                }
                var id=ids.Count==1?ids.First():ui.Selection.PickObject(ObjectType.Element,new SlabCommand.OnlyFloor(),
                    "Выберите плиту для совмещения с расчётным полем").ElementId;
                var floor=doc.GetElement(id) as Floor;
                if(floor==null)return Explain("Выберите плиту перекрытия или фундаментную плиту текущей модели.");
                return OnFloor(app,floor,operation);
            }
            catch(Autodesk.Revit.Exceptions.OperationCanceledException){return Result.Cancelled;}
            catch(Exception ex)
            {
                Log.Error(operation,ex);
                return Explain(ex.Message+"\nКод операции "+operation);
            }
        }

        internal static Result OnFloor(UIApplication app,Floor floor,string operation,
            TrueBIM.Structures.Core.LayoutPlan draft=null,System.Windows.Window owner=null)
        {
            var ui=app.ActiveUIDocument;
            var doc=ui.Document;var view=doc.ActiveView;
            if(!doc.Equals(floor.Document))return Explain("Вернитесь в документ выбранной плиты.");
            var snapshot=SlabReader.Read(floor);
            if(!snapshot.IsRectangular)return Explain("Подбор по изополям доступен для прямоугольной плиты. Для многоугольного фона используйте «Сетки плиты и торцы».");
            var covers=SlabReader.Covers(floor);
            var state=RebarWriter.Inspect(floor);
            var version=floor.VersionGuid;var viewId=view.Id;
            string unavailable="";double angle=0;int scale=50;
            bool existing=false;
            try
            {
                angle=IsoOverlay.Angle(snapshot,view);
                scale=view.Scale;
                existing=IsoOverlay.Has(floor,view);
            }
            catch(InvalidOperationException ex){unavailable=ex.Message;}
            string blocked=state.BlockReason;
            if(doc.IsReadOnly || doc.IsModifiable)blocked=unavailable="Изменение модели сейчас недоступно.";
            var dialog=new IsoWindow(snapshot,SlabReader.Types(doc),covers,blocked,angle,scale,unavailable,existing);
            if(draft!=null)dialog.EnableDraft(draft);
            dialog.EnableObserved(delegate
            {
                if(!floor.IsValidObject || floor.VersionGuid!=version || floor.UniqueId!=snapshot.Key ||
                    !ui.Document.Equals(doc))throw new InvalidOperationException("Плита изменилась. Выберите её заново.");
                return new AuditCommand.Reader(floor,snapshot).Read();
            });
            // This callback runs only on explicit request, synchronously inside
            // the modal external command. No API object is passed to the worker.
            if(state.OwnedCount>0 && string.IsNullOrEmpty(blocked))
                dialog.EnableBackground(delegate
                {
                    if(!floor.IsValidObject || floor.VersionGuid!=version || floor.UniqueId!=state.HostKey ||
                       !ui.Document.Equals(doc))
                        throw new InvalidOperationException("Плита изменилась. Выберите её заново.");
                    var now=RebarWriter.Inspect(floor);
                    if(!string.IsNullOrEmpty(now.BlockReason) || now.Fingerprint!=state.Fingerprint)
                        throw new InvalidOperationException("Арматура изменилась. Проверьте раскладку заново.");
                    return IsoBackground.Read(snapshot,new AuditCommand.Reader(floor,snapshot).Read());
                });
            if(owner!=null)dialog.Owner=owner;
            else new WindowInteropHelper(dialog).Owner=app.MainWindowHandle;
            DxfPlan.Frame prepared = null;
            string initialDxf = null;
            if (unavailable == "")
            {
                try
                {
                    initialDxf = IsoOverlay.DxfField(floor, view);
                    var saved = DxfPlan.Resolve(floor, view, snapshot, initialDxf);
                    dialog.EnableDxf(saved, initialDxf != null, DxfRefresh.Warning(floor.UniqueId),
                        async (settings, geometry, token) =>
                        {
                            var result = await Task.Run(() => DxfPlan.Prepare(snapshot, angle, settings, geometry, token), token);
                            if (token.IsCancellationRequested) { result.Dispose(); return; }
                            prepared = result;
                        });
                }
                catch (Exception ex)
                {
                    Log.Error("dxf.settings", ex);
                    dialog.EnableDxf(null, false, "DXF. " + ex.Message, null);
                }
            }
            try
            {
                if(dialog.ShowDialog()!=true)return Result.Cancelled;
                if(!floor.IsValidObject || floor.VersionGuid!=version || viewId!=doc.ActiveView.Id ||
                    !SlabReader.Covers(floor).SequenceEqual(covers) || !ui.Document.Equals(doc))
                    return Explain("Плита, защитные слои или вид изменились. Откройте команду заново.");
                if(dialog.Action==IsoAction.Dxf || dialog.Action==IsoAction.RemoveDxf)
                {
                    if(unavailable!="" || IsoOverlay.DxfField(floor,view)!=initialDxf)
                        return Explain("План или подложка изменились. Проверьте DXF ещё раз.");
                    if(dialog.Action==IsoAction.RemoveDxf)
                    {
                        if(!Confirm("Снять DXF этой плиты с активного плана?",
                            "Численное изополе и арматура останутся на месте."))return Result.Cancelled;
                        TaskDialog.Show(Title,DxfPlan.Remove(floor,view));
                    }
                    else
                    {
                        var message = DxfPlan.Write(floor, view, snapshot, prepared);
                        prepared.Dispose();
                        TaskDialog.Show(Title, message);
                    }
                    return Result.Succeeded;
                }
            }
            finally { prepared?.Dispose(); }
            if(dialog.Action==IsoAction.Remove)
            {
                if(!Confirm("Снять изополе этой плиты с активного плана?","Арматура останется на месте."))return Result.Cancelled;
                TaskDialog.Show(Title,IsoOverlay.Remove(floor,view));
                return Result.Succeeded;
            }
            var map=dialog.Map;var file=dialog.DataFile;var t=map.Registration;
            string info=string.Format("ЛИРА   Z = {0:0.###} мм, угол ({1:0.###}, {2:0.###}) мм, поворот {3}°.\n",
                t.Z,t.X,t.Y,t.Turn*90);
            RebarWriter.Changes delta=null;
            if (dialog.Raster == null || (dialog.Raster.Revision != null &&
                (dialog.Raster.Revision.Unverified || dialog.RevisionSource == null)))
                return Explain("Проверьте исходные данные и сверку ревизий перед записью.");
            if(dialog.Action==IsoAction.Reinforce)
            {
                if (dialog.Raster.Filtered || dialog.RevisionSource != null)
                    return Explain("Для армирования вернитесь к текущему расчёту и включите все диапазоны.");
                if(map.Unverified!=0 || map.BlockReason!="" || dialog.Steel==null)
                    return Explain("Нужны сверенные расчётные поля и актуальная раскладка.");
                var plan=dialog.Steel.Plan;
                delta=new RebarWriter.Changes(snapshot,plan,state);
                string change=RebarWriter.DescribeChanges(delta);
                if(delta.AddCount==0 && delta.Remove.Count==0)return Explain(change);
                if(!Confirm("Записать четыре сетки по полной требуемой As?",info+dialog.Selected+"\n"+change+"\n"+
                    (delta.Remove.Count>0?"Старые сетки и обрамления TrueBIM · КР, отсутствующие в новом плане, будут удалены.\n":"")+
                    string.Join(" ",plan.Warnings)))return Result.Cancelled;
            }
            else if(dialog.Action!=IsoAction.Overlay)return Result.Cancelled;
            else if((existing || map.Unverified>0) && !Confirm(existing?"Заменить изополе на этом плане?":"Поместить подложку для проверки?",
                info+IsoFace.Labels[dialog.Component]+(map.Unverified>map.Rotated?"\nЗначения ASP не сверены.":"")+
                (map.Rotated>0?"\nСерые зоны исключены из-за поворота местных осей.":"")))
                return Result.Cancelled;
            string result;
            using(file.LockUnchanged())
            using(file.LockTable())
            using(dialog.RevisionSource==null?null:dialog.RevisionSource.LockUnchanged())
            using(dialog.RevisionSource==null?null:dialog.RevisionSource.LockTable())
            {
                if(delta!=null)result=RebarWriter.Apply(floor,delta);
                else
                {
                    var frame=dialog.Raster;
                    result=IsoOverlay.Place(floor,view,snapshot,frame.Png,frame.WidthMm,frame.HeightMm,0,
                        frame.OffsetUpMm,IsoFace.Labels[dialog.Component]+" "+file.Hash+
                        (dialog.RevisionSource==null?"":" Δ "+dialog.RevisionSource.Hash)+
                        (frame.Filtered?" · фильтр":"")+" "+(dialog.RevisionSource==null?info.Trim():"Z="+t.Z+" мм"));
                }
            }
            Log.Write(operation,"iso="+dialog.Action+" sha256="+file.Hash+" cells="+map.Patches.Count);
            TaskDialog.Show(Title,result);
            return Result.Succeeded;
        }
        static bool Confirm(string title,string details)
        {
            using(var d=new TaskDialog(Title){MainInstruction=title,MainContent=details,
                CommonButtons=TaskDialogCommonButtons.Yes|TaskDialogCommonButtons.Cancel,DefaultButton=TaskDialogResult.Cancel})
                return d.Show()==TaskDialogResult.Yes;
        }
        static Result Explain(string text){TaskDialog.Show(Title,text);return Result.Cancelled;}
    }
}
