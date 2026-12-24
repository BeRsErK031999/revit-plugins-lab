using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace MaxToolsPrint.Revit
{
    [Transaction(TransactionMode.Manual)]
    public class PrintCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uiDocument = commandData.Application.ActiveUIDocument;
            if (uiDocument == null)
            {
                TaskDialog.Show("MaxToolsPrint", "Открой проект Revit перед запуском печати.");
                return Result.Cancelled;
            }

            App.OpenPrintWindow(uiDocument,commandData.Application);
            return Result.Succeeded;
        }

        // A view-scoped collector or ViewSheet.Outline can force graphics generation.
        internal static Dictionary<ElementId,Tuple<double,double>> ReadTitleBlockSizes(Document document,HashSet<ElementId> selected=null){
            var sizes=new Dictionary<ElementId,Tuple<double,double>>();
            using(var blocks=new FilteredElementCollector(document)){
                foreach(Element block in blocks.OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType()){
                    var sheetId=block.OwnerViewId;
                    if(sheetId==ElementId.InvalidElementId||(selected!=null&&!selected.Contains(sheetId)))continue;
                    var width=block.get_Parameter(BuiltInParameter.SHEET_WIDTH);
                    var height=block.get_Parameter(BuiltInParameter.SHEET_HEIGHT);
                    if(width==null||height==null||width.StorageType!=StorageType.Double||height.StorageType!=StorageType.Double)continue;
                    double w=width.AsDouble()*304.8,h=height.AsDouble()*304.8;
                    if(w<=0||h<=0)continue;
                    var size=Tuple.Create(w,h);
                    if(sizes.TryGetValue(sheetId,out var prior)&&
                        (prior==null||!PrintJobRules.SamePage(prior.Item1,prior.Item2,w,h)))sizes[sheetId]=null;
                    else sizes[sheetId]=size;
                }
            }
            return sizes;
        }

        internal static IList<PrintSheetItem> CollectSheets(Document document)
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();
            var sizes=ReadTitleBlockSizes(document);
            var sizeMs=clock.ElapsedMilliseconds;
            var result=new FilteredElementCollector(document)
                .OfClass(typeof(ViewSheet))
                .Cast<ViewSheet>()
                .Where(sheet => !sheet.IsPlaceholder && sheet.CanBePrinted)
                .Select(sheet => new PrintSheetItem(
                    sheet.Id, sheet.UniqueId,
                    sheet.SheetNumber,
                    sheet.Name,
                    SheetMetadata.ReadTom(sheet).Trim(),sizes.TryGetValue(sheet.Id,out var size)&&size!=null?PrintJobRules.SizeLabel(size.Item1,size.Item2):"—"))
                .OrderBy(item => item.Tom == SheetMetadata.EmptyTomLabel)
                .ThenBy(item => item.Tom, SheetMetadata.NaturalStringComparer.Instance)
                .ThenBy(item => item.Number, SheetMetadata.NaturalStringComparer.Instance)
                .ToList();
            PrintPdfStore.Log("PRINT LIST sheets="+result.Count+" sizesMs="+sizeMs+" totalMs="+clock.ElapsedMilliseconds);
            return result;
        }
    }
}
