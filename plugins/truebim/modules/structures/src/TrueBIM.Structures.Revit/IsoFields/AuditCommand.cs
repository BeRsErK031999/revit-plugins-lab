using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;
using TrueBIM.Structures.UI.IsoFields;

namespace TrueBIM.Structures.Revit.IsoFields
{
    // A separate read-only command also works on unmanaged and third-party sets.
    [Transaction(TransactionMode.ReadOnly)]
    public sealed class AuditCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)
        {
            try
            {
                var app=data.Application;
                var ui=app.ActiveUIDocument;
                if(ui==null || ui.Document.IsFamilyDocument || ui.Document.IsLinked ||
                    App.Active!=null || AtomicUpdate.IsPending)
                    throw new InvalidOperationException("Откройте проект и завершите редактирование арматуры.");
                var ids=ui.Selection.GetElementIds();
                if(ids.Count>1)throw new InvalidOperationException("Выберите одну плиту.");
                var id=ids.Count==1 ? ids.First() : ui.Selection.PickObject(ObjectType.Element,
                    new SlabCommand.OnlyFloor(),"Выберите плиту для проверки фактической As").ElementId;
                var floor=ui.Document.GetElement(id) as Floor;
                if(floor==null)throw new InvalidOperationException("Нужна плита текущей модели.");
                var slab=SlabReader.Read(floor);
                if(!slab.IsRectangular)throw new InvalidOperationException("Сверка As доступна для прямоугольной плиты.");
                var survey=new Reader(floor,slab).Read();
                var dialog=new IsoWindow(slab,survey);
                new WindowInteropHelper(dialog).Owner=app.MainWindowHandle;
                dialog.ShowDialog();
                return Result.Succeeded;
            }
            catch(Autodesk.Revit.Exceptions.OperationCanceledException){return Result.Cancelled;}
            catch(Exception e)
            {
                Log.Error("iso.audit",e);
                TaskDialog.Show("TrueBIM · КР · Проверка As",e.Message);
                return Result.Cancelled;
            }
        }

        internal sealed class Reader
        {
            readonly Floor floor;
            readonly SlabSnapshot slab;
            readonly List<BarPath> paths=new List<BarPath>();
            readonly Dictionary<long,BarTypeSpec> types=new Dictionary<long,BarTypeSpec>();
            readonly Stopwatch clock=Stopwatch.StartNew();
            int scanned,skipped;

            internal Reader(Floor floor,SlabSnapshot slab){this.floor=floor;this.slab=slab;}
            internal IsoSurvey Read()
            {
                using(var data=RebarHostData.GetRebarHostData(floor))
                {
                    if(data==null)throw new InvalidOperationException("У плиты нет данных об арматуре.");
                    if(data.GetRebarContainersInHost().Count!=0 || data.GetFabricAreasInHost().Count!=0 ||
                       data.GetFabricSheetsInHost().Count!=0 || data.GetPathReinforcementsInHost().Count!=0)
                        throw new InvalidOperationException("Обнаружены контейнеры, сварные сетки или системы по траектории. Для сравнения нужны стержни, массивы или системы по площади.");
                    foreach(var bar in data.GetRebarsInHost())
                    {
#if !REVIT2022
                        // Local detailing must never inflate the measured background.
                        if(RebarWriter.IsOpening(bar)) continue;
#endif
                        ReadPositions(bar,bar.NumberOfBarPositions,bar.DoesBarExistAtPosition,
                            i=>bar.GetTransformedCenterlineCurves(false,false,false,MultiplanarOption.IncludeAllMultiplanarCurves,i));
                    }
                    var seen=new HashSet<long>();
                    foreach(var area in data.GetAreaReinforcementsInHost())
                    {
                        var ids=area.GetRebarInSystemIds();
                        if(ids.Count==0)throw new InvalidOperationException("В системе по площади недоступны физические стержни.");
                        foreach(var id in ids)
                        {
                            if(!seen.Add(id.NumericValue()))continue;
                            var set=floor.Document.GetElement(id) as RebarInSystem;
                            if(set==null || set.GetHostId()!=floor.Id || set.SystemId!=area.Id)
                                throw new InvalidOperationException("Не подтверждена принадлежность стержней этой плите.");
                            ReadPositions(set,set.NumberOfBarPositions,set.DoesBarExistAtPosition,
                                i=>set.GetTransformedCenterlineCurves(false,false,false,i));
                        }
                    }
                }
                var result=new IsoSurvey(slab,paths,skipped,CancellationToken.None);
                if(result.Included==0)throw new InvalidOperationException("Нет прямых горизонтальных стержней по локальным осям плиты.");
                return result;
            }

            void ReadPositions(Element item,int count,Func<int,bool> exists,Func<int,IList<Curve>> get)
            {
                if(count<1 || count>25000-scanned)throw new InvalidOperationException("Лимит сверки — 25 000 позиций на плите.");
                scanned+=count;
                var typeId=item.GetTypeId();
                BarTypeSpec spec;
                if(!types.TryGetValue(typeId.NumericValue(),out spec))
                {
                    var t=floor.Document.GetElement(typeId) as RebarBarType;
                    if(t==null)throw new InvalidOperationException("Тип стержня недоступен.");
                    spec=new BarTypeSpec(t.UniqueId,((Element)t).Name,Mm(t.BarModelDiameter),
                        Mm(t.StandardBendDiameter),t.VersionGuid,Mm(t.BarNominalDiameter));
                    types.Add(typeId.NumericValue(),spec);
                }
                for(int i=0;i<count;i++)
                {
                    if(clock.ElapsedMilliseconds>5000)
                        throw new InvalidOperationException("Чтение геометрии заняло больше 5 с. Неполные данные не использованы.");
                    if(!exists(i))continue;
                    var curves=get(i);
                    try
                    {
                        if(curves.Count!=1 || !(curves[0] is Line) || !curves[0].IsBound){skipped++;continue;}
                        var a=Local(curves[0].GetEndPoint(0));var b=Local(curves[0].GetEndPoint(1));
                        paths.Add(new BarPath(item.Id.NumericValue()+"/"+(i+1),"Survey",spec,new[]{a,b},Mm(curves[0].Length)));
                    }
                    finally{foreach(var curve in curves)curve.Dispose();}
                }
            }

            static double Mm(double feet){return UnitUtils.ConvertFromInternalUnits(feet,UnitTypeId.Millimeters);}
            PointMm Local(XYZ p)
            {
                double x=Mm(p.X)-slab.Origin.X,y=Mm(p.Y)-slab.Origin.Y;
                return new PointMm(x*slab.AxisX.X+y*slab.AxisX.Y,x*slab.AxisY.X+y*slab.AxisY.Y,Mm(p.Z)-slab.Origin.Z);
            }
        }
    }
}
