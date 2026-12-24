using System;
using System.Collections.Generic;
using Autodesk.Revit.UI;
using System.Windows.Media;
using System.Windows;
namespace MaxToolsPrint.Revit {
 public sealed class App:IExternalApplication {
    private static PrintWindow _printWindow;
    private static PrintExternalEventHandler _printHandler;
    private static ExternalEvent _printExternalEvent;
    public Result OnStartup(UIControlledApplication app){
        var panel=app.CreateRibbonPanel("MaxTools Print");
        var data=new PushButtonData("MaxToolsPrintStandalone","Печать\nлистов",typeof(App).Assembly.Location,typeof(PrintCommand).FullName);
        data.ToolTip="Печать и экспорт листов в PDF, DWG и DXF";
        var drawing=new DrawingGroup();
        using(var dc=drawing.Open()){
            var pen=new Pen(new SolidColorBrush(Color.FromRgb(45,121,199)),2);
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,32,32));
            dc.DrawGeometry(null,pen,Geometry.Parse("M8,10 V3 H24 V10 M8,23 H3 V10 H29 V23 H24 M8,17 H24 V29 H8 Z M22,14 H25 M11,21 H21 M11,25 H18"));
        }
        var image=new DrawingImage(drawing);image.Freeze();data.LargeImage=image;data.Image=image;
        panel.AddItem(data);return Result.Succeeded;
    }
    public Result OnShutdown(UIControlledApplication app){
        _printWindow?.ShutdownPrint();
        return Result.Succeeded;
    }
        internal static void OpenPrintWindow(UIDocument uiDocument,UIApplication uiApplication)
        {
            Autodesk.Revit.DB.Document document = uiDocument.Document;
            if (_printWindow != null && _printWindow.IsVisible)
            {
                if (_printWindow.IsForDocument(document))
                {
                    _printWindow.Activate();
                    return;
                }
                _printWindow.Close();
                // Closing an active batch requests cancellation; it may keep the window alive until the current job completes.
                if(_printWindow!=null&&_printWindow.IsVisible)return;
            }

            var sheets = PrintCommand.CollectSheets(document);
            IList<string> dwgSetups;
            try { dwgSetups = Autodesk.Revit.DB.BaseExportOptions.GetPredefinedSetupNames(document); }
            catch { dwgSetups = new List<string>(); }

            _printHandler = new PrintExternalEventHandler(document);
            _printExternalEvent = ExternalEvent.Create(_printHandler);
            _printWindow = new PrintWindow(document, sheets, dwgSetups, _printHandler, _printExternalEvent,uiApplication);
            _printWindow.Closed += delegate
            {
                _printWindow = null;
                _printHandler = null;
                if (_printExternalEvent != null)
                {
                    try { _printExternalEvent.Dispose(); } catch { }
                    _printExternalEvent = null;
                }
            };
            _printWindow.Show();
        }

 }
}
