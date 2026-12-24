using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using WpfGrid = System.Windows.Controls.Grid;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfImage = System.Windows.Controls.Image;
using WpfBinding = System.Windows.Data.Binding;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;

namespace MaxToolsPrint.Revit
{
    internal sealed partial class PrintWindow : MaxToolsPrint.Shared.MaxToolsWindow
    {
        private readonly Document _document;
        private readonly PrintExternalEventHandler _handler;
        private readonly ExternalEvent _externalEvent;
        private readonly ObservableCollection<PrintSheetItem> _sheets;
        private int _lastOutputMode;
        private readonly WpfComboBox _printerCombo;
        private readonly WpfComboBox _colorCombo;
        private readonly WpfComboBox _paperCombo;
        private readonly PrintPreferences _preferences=PrintPreferences.Load();
        private IList<PrintPaper> _papers=new List<PrintPaper>();
        private bool _papersLoading, _closed, _closing, _eventsDetached, _activeDocument=true, _preparingPdf, _cancelPreparation;
        private DockPanel _selectButtons;
        private Button _browseButton;
        private readonly Dictionary<string,IList<PrintPaper>> _paperCache=new Dictionary<string,IList<PrintPaper>>(StringComparer.OrdinalIgnoreCase);
        private int _paperReadVersion;
        private readonly CheckBox _previewCheck;
        private readonly DispatcherTimer _previewTimer, _batchTimer;
        private DispatcherTimer _previewLayoutTimer;
        private bool _previewLayoutAnimating;
        private readonly PrintPreviewCache<BitmapSource> _previewCache=new PrintPreviewCache<BitmapSource>(PrintJobRules.PreviewCacheLimit);
        private long _previewVersion;
        private readonly ProgressBar _progress;
        private readonly Autodesk.Revit.ApplicationServices.Application _revitApplication;
        private readonly UIApplication _uiApplication;
        private readonly string _defaultDwgSetup;
        private string DwgSetupName=>_defaultDwgSetup;
        private string PaperName=>(_paperCombo.SelectedItem as PrintPaper)?.Name;
        private int DwgColor=>0; // Always use colors as displayed in the view.
        private readonly WpfTextBox _folderBox, _editableFolderBox;
        private readonly Button _editableBrowseButton;
        private readonly CheckBox _combinePdfCheck;
        private readonly DataGrid _sheetGrid;
        private readonly WpfComboBox _tomFilter;
        private bool _changingTom;
        private readonly WpfImage _previewImage;
        private readonly TextBlock _previewTitle;
        private readonly TextBlock _status;
        private readonly Button _exportButton;
        private readonly CheckBox _pdfFormatCheck;
        private readonly CheckBox _editableFormatsCheck;
        private readonly Button _editableSettingsButton;
        private readonly CheckBox _updateModeCheck;
        private bool _busy, _waitingForFile, _selectionEdited;
        private void WaitingControls(bool waiting){
            _waitingForFile=waiting;
            _exportButton.Content=waiting?"Остановить ожидание":"Экспортировать";
            _exportButton.IsEnabled=waiting||(!_busy&&_activeDocument);
            _sheetGrid.IsEnabled=_selectButtons.IsEnabled=_tomFilter.IsEnabled=waiting||!_busy;
        }

        private PrintSheetItem _rangeAnchor;

        public PrintWindow(
            Document document,
            IList<PrintSheetItem> sheets,
            IList<string> dwgSetups,
            PrintExternalEventHandler handler,
            ExternalEvent externalEvent,UIApplication uiApplication):base(true)
        {
            _document = document;
            _revitApplication=document.Application;_uiApplication=uiApplication;
            _previewTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(PrintJobRules.PreviewDelayMs)};
            _revision=SavedRevision();
            Task.Run(TrimDisk);
            _warmTimer.Tick+=delegate{WarmNext();};
            StateChanged+=delegate{if(CanPreview()&&WindowState!=System.Windows.WindowState.Minimized)RequestPreview(false);};
            _previewTimer.Tick+=(sender,args)=>{_previewTimer.Stop();StartPreview();};
            _handler = handler;
            _externalEvent = externalEvent;
            _batchTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(400)};
            _batchTimer.Tick+=(sender,args)=>{
                if(_closed||!_busy){_batchTimer.Stop();return;}
                if(!_preparingPdf&&_handler.OutputReady)RaiseExternalEvent();
            };
            _sheets = new ObservableCollection<PrintSheetItem>(sheets ?? new List<PrintSheetItem>());

            Title = "MaxTools Print (отдельный) — Печать листов • "+PrintPdfStore.BuildVersion;
            AlgorithmLogPath=PrintPdfStore.LogPath;
            PrintPdfStore.Log("WINDOW OPEN build="+PrintPdfStore.BuildVersion+" assembly="+typeof(PrintWindow).Assembly.FullName+" location="+typeof(PrintWindow).Assembly.Location+" moduleId="+typeof(PrintWindow).Assembly.ManifestModule.ModuleVersionId+" Revit="+_revitApplication.VersionNumber+" build="+_revitApplication.VersionBuild+" project="+document.Title+" sheets="+_sheets.Count);
            PrintPdfStore.Log("MOTION THEME "+MotionThemeStatus);
            PrintPdfStore.Log("MOTION CONFIG systemClientAnimation="+SystemParameters.ClientAreaAnimation+" override=True previewMs="+PrintMotion.PreviewMs+" groupMs="+PrintMotion.TomMs+" selectionMs="+PrintMotion.SelectionMs);
            Width = 1160;
            Height = 820;
            MinWidth = 1050;
            MinHeight = 680;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            new WindowInteropHelper(this).Owner = Process.GetCurrentProcess().MainWindowHandle;
            Background = BrushFromHex("#F3F6FC");
            FontFamily = new FontFamily("Segoe UI");
            UseLayoutRounding=true;
            FontSize = 13;
            Foreground=BrushFromHex("#17243A");
            ResizeMode = ResizeMode.CanResize;

            var root = new WpfGrid { Margin = new Thickness(16,12,16,12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Content = root;

            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            WpfGrid.SetRow(header, 0);
            root.Children.Add(_titleBar);
            header.Margin=new Thickness(0,0,350,0);
            _titleBar.Margin=new Thickness(0,0,0,12);
            _titleBar.Children.Add(header);
            header.Children.Add(new TextBlock
            {
                Text = "Печать и экспорт листов",
                FontSize = 24,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex("#17243A")
            });
            header.Children.Add(new TextBlock
            {
                Text = "Выбери листы, проверь предпросмотр, экспортируй в PDF / DWG или отправь на принтер.",
                FontSize = 12,
                TextWrapping=TextWrapping.Wrap,
                Foreground = BrushFromHex("#64748B"),
                Margin = new Thickness(0, 3, 0, 0)
            });

            var cards=new WpfGrid{Margin=new Thickness(0,0,0,12)};
            cards.ColumnDefinitions.Add(new ColumnDefinition());
            cards.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(12)});
            cards.ColumnDefinitions.Add(new ColumnDefinition());
            var settings=SettingsGrid(2);
            var paths=SettingsGrid(1);
            var printCard=Section("Параметры печати",PrinterShape,settings);
            var pathCard=Section("Параметры экспорта",FolderShape,paths);
            WpfGrid.SetColumn(pathCard,2);
            cards.Children.Add(printCard);cards.Children.Add(pathCard);
            WpfGrid.SetRow(cards,1);root.Children.Add(cards);

            _printerCombo = CreateCombo();
            Pdf24AutoSave.Recover();
            try
            {
                foreach (string printer in PrinterSettings.InstalledPrinters)
                    _printerCombo.Items.Add(printer);
            }
            catch { /* The Windows print spooler may be unavailable; CAD export remains available. */ }
            string defaultPrinter = string.Empty;
            try { defaultPrinter = new PrinterSettings().PrinterName; } catch { }
            if(_printerCombo.Items.Contains(_preferences.Printer)) _printerCombo.SelectedItem=_preferences.Printer;
            else if (!string.IsNullOrWhiteSpace(_preferences.Printer))
                _printerCombo.ToolTip="Принтер «"+_preferences.Printer+"» недоступен. Выберите принтер.";
            else if (!string.IsNullOrWhiteSpace(defaultPrinter) && _printerCombo.Items.Contains(defaultPrinter))
                _printerCombo.SelectedItem = defaultPrinter;
            else if (_printerCombo.Items.Count > 0)
                _printerCombo.SelectedIndex = 0;


            AddSetting(settings, 0, 0, "Принтер", _printerCombo);
            WpfGrid.SetColumnSpan(settings.Children[0],2);
            if (_printerCombo.Items.Count == 0) _printerCombo.ToolTip = "Windows не вернул установленных принтеров. Доступен только экспорт DWG.";

            _colorCombo = CreateCombo();
            _colorCombo.Items.Add("Цветная");
            _colorCombo.Items.Add("Ч/Б — чёрные линии");
            _colorCombo.SelectedIndex = _preferences.Color?0:1;
            AddSetting(settings, 1, 1, "Режим цвета", _colorCombo);

            _paperCombo=CreateCombo();
            _paperCombo.Items.Add("Авто — формат листа");_paperCombo.SelectedIndex=0;
            AddSetting(settings,0,1,"Бумага / 100%",_paperCombo);
            // Keep the existing automatic preset lookup; remove unrequested DWG controls.
            _defaultDwgSetup=(dwgSetups??new List<string>()).FirstOrDefault(x=>x.IndexOf("Задано в виде",StringComparison.OrdinalIgnoreCase)>=0);

            _folderBox = new WpfTextBox
            {
                Height = 32,
                VerticalContentAlignment = VerticalAlignment.Center,
                Text = PrintPdfStore.LoadFolder(),
                Margin = new Thickness(0, 0, 6, 0)
            };
            var folderPanel = new WpfGrid();
            folderPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            folderPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            folderPanel.Children.Add(_folderBox);
            var browse = _browseButton=CreateButton("Обзор…", false);
            WpfGrid.SetColumn(browse, 1);
            folderPanel.Children.Add(browse);
            browse.Click += BrowseFolder_Click;
            _folderBox.LostKeyboardFocus += delegate { PrintPdfStore.RememberFolder(_folderBox.Text); };
            Closed += delegate { PrintPdfStore.RememberFolder(_folderBox.Text); };
            FolderIcon(folderPanel,_folderBox);Decorate(browse,FolderShape);browse.Height=32;
            AddSetting(paths, 0, 0, "Папка экспорта PDF", folderPanel);
            _editableFolderBox=new WpfTextBox{Height=32,VerticalContentAlignment=VerticalAlignment.Center,
                Text=string.IsNullOrWhiteSpace(_preferences.EditableFolder)?_folderBox.Text:_preferences.EditableFolder,
                Margin=new Thickness(0,0,6,0)};
            var editableFolderPanel=new WpfGrid();
            editableFolderPanel.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            editableFolderPanel.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            editableFolderPanel.Children.Add(_editableFolderBox);
            _editableBrowseButton=CreateButton("Обзор…",false);
            WpfGrid.SetColumn(_editableBrowseButton,1);editableFolderPanel.Children.Add(_editableBrowseButton);
            _editableBrowseButton.Click+=delegate{
                using(var dialog=new System.Windows.Forms.FolderBrowserDialog{Description="Выбери папку для экспорта редактируемых форматов",ShowNewFolderButton=true}){
                    if(Directory.Exists(_editableFolderBox.Text))dialog.SelectedPath=_editableFolderBox.Text;
                    if(dialog.ShowDialog()==System.Windows.Forms.DialogResult.OK){_editableFolderBox.Text=dialog.SelectedPath;SavePreferences();}
                }
            };
            FolderIcon(editableFolderPanel,_editableFolderBox);Decorate(_editableBrowseButton,FolderShape);_editableBrowseButton.Height=32;
            AddSetting(paths,0,1,"Папка экспорта ред. форматов",editableFolderPanel);


            _combinePdfCheck = new CheckBox
            {
                Content = "Объединить листы в один PDF",
                IsChecked = _preferences.Combine,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = BrushFromHex("#17243A"),
                Margin = new Thickness(3, 5, 0, 2),
                ToolTip = "Если выключено, Revit создаст отдельный PDF для каждого листа. При объединении карта страниц сохраняется автоматически; межлистовые ссылки могут отсутствовать."
            };
            _updateModeCheck=new CheckBox{Content="Обновить готовый PDF",IsChecked=false,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(20,5,0,2)};
            var pdfOptions=new WrapPanel{Orientation=Orientation.Horizontal};
            pdfOptions.Children.Add(_combinePdfCheck);pdfOptions.Children.Add(_updateModeCheck);
            WpfGrid.SetColumnSpan(pdfOptions,2);WpfGrid.SetRow(pdfOptions,2);settings.Children.Add(pdfOptions);

            var main = new WpfGrid();
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            WpfGrid.SetRow(main, 2);
            root.Children.Add(main);

            var listPanel = new WpfGrid();
            listPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            listPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            listPanel.Margin=new Thickness(10,8,10,9);
            _previewCheck=new CheckBox{Content="Предпросмотр",IsChecked=_preferences.Preview,VerticalAlignment=VerticalAlignment.Center};
            var sheetCard=Section("Листы проекта",LayersShape,listPanel,_previewCheck);
            WpfGrid.SetColumn(sheetCard,0);
            main.Children.Add(sheetCard);
            var selectButtons = _selectButtons=new DockPanel { LastChildFill=false,Margin=new Thickness(0,0,0,6) };
            listPanel.Children.Add(selectButtons);
            WpfGrid.SetRow(selectButtons,1);
            var allButton = CreateButton("Все", false);
            allButton.Margin = new Thickness(0, 0, 5, 0);
            allButton.Click += delegate { SetAllSelected(true); };
            SelectionCaption(allButton);selectButtons.Children.Add(allButton);
            var noneButton = CreateButton("Снять", false);
            noneButton.Click += delegate { SetAllSelected(false); };
            SelectionCaption(noneButton);selectButtons.Children.Add(noneButton);

            listPanel.RowDefinitions.Insert(1, new RowDefinition { Height = GridLength.Auto });
            var filters=new WpfGrid{Margin=new Thickness(-3,0,-3,1)};
            filters.ColumnDefinitions.Add(new ColumnDefinition());
            filters.ColumnDefinitions.Add(new ColumnDefinition());
            filters.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            listPanel.Children.Add(filters);
            var sets=CreateSetPanel(document);
            _tomFilter = CreateCombo();
            _tomFilter.Margin = new Thickness(0);
            _tomFilter.Items.Add(SheetMetadata.AllTomsLabel);
            foreach (var tom in _sheets.Select(x => x.Tom).Distinct().OrderBy(x => x, SheetMetadata.NaturalStringComparer.Instance)) _tomFilter.Items.Add(tom);
            _tomFilter.SelectedIndex = 0;
            _tomFilter.ToolTip = "Показывать и выводить листы только выбранного тома. Скрытые отметки сохраняются.";
            AddSetting(filters,0,0,"Том",_tomFilter);
            AddSetting(filters,1,0,"Набор",sets);

            _sheetGrid = new DataGrid
            {
                AutoGenerateColumns = false,
                IsReadOnly = true,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                CanUserReorderColumns = false,
                CanUserSortColumns = true,
                SelectionMode = DataGridSelectionMode.Single,
                SelectionUnit = DataGridSelectionUnit.FullRow,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.None,
                HorizontalGridLinesBrush = BrushFromHex("#E7ECF3"),
                ItemsSource = _sheets,
                RowHeaderWidth = 0,
                MinRowHeight = 32,
                Background = Brushes.White,
                BorderThickness = new Thickness(0),
                ColumnHeaderHeight = 35,
                FontSize = 13
            };
            VirtualizingPanel.SetIsVirtualizingWhenGrouping(_sheetGrid,true);
            VirtualizingPanel.SetVirtualizationMode(_sheetGrid,VirtualizationMode.Recycling);
            // Preserve row virtualization but allow fractional-pixel layout
            // during a group-height animation rather than jumping whole rows.
            VirtualizingPanel.SetScrollUnit(_sheetGrid,ScrollUnit.Pixel);
            _sheetGrid.EnableRowVirtualization=true;
            _sheetGrid.AlternationCount=2;
            var rowStyle=new Style(typeof(DataGridRow));
            rowStyle.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty,Brushes.White));
            rowStyle.Setters.Add(new Setter(System.Windows.Controls.Control.BorderBrushProperty,Brushes.Transparent));
            rowStyle.Setters.Add(new Setter(System.Windows.Controls.Control.BorderThicknessProperty,new Thickness(1)));
            rowStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(0)));
            rowStyle.Setters.Add(new Setter(System.Windows.Controls.Control.VerticalContentAlignmentProperty,VerticalAlignment.Center));
            var alternate=new Trigger{Property=ItemsControl.AlternationIndexProperty,Value=1};
            alternate.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty,BrushFromHex("#F3F6FC")));
            rowStyle.Triggers.Add(alternate);
            var hover=new Trigger{Property=UIElement.IsMouseOverProperty,Value=true};
            hover.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty,BrushFromHex("#F0F7FF")));
            hover.Setters.Add(new Setter(System.Windows.Controls.Control.BorderBrushProperty,BrushFromHex("#D3E5F6")));
            rowStyle.Triggers.Add(hover);
            var marked=new Trigger{Property=DataGridRow.IsSelectedProperty,Value=true};
            marked.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty,BrushFromHex("#EFF6FE")));
            marked.Setters.Add(new Setter(System.Windows.Controls.Control.BorderBrushProperty,BrushFromHex("#C7DBEF")));
            rowStyle.Triggers.Add(marked);
            AttachBands();
            _sheetGrid.RowStyle=rowStyle;
            var cellStyle=new Style(typeof(DataGridCell));
            cellStyle.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty,Brushes.Transparent));
            cellStyle.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty,BrushFromHex("#17243A")));
            cellStyle.Setters.Add(new Setter(System.Windows.Controls.Control.BorderThicknessProperty,new Thickness(0)));
            cellStyle.Setters.Add(new Setter(System.Windows.Controls.Control.VerticalContentAlignmentProperty,VerticalAlignment.Center));
            cellStyle.Setters.Add(new Setter(System.Windows.Controls.Control.PaddingProperty,new Thickness(8,0,8,0)));
            var current=new Trigger{Property=DataGridCell.IsSelectedProperty,Value=true};
            current.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty,Brushes.Transparent));
            current.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty,BrushFromHex("#17243A")));
            cellStyle.Triggers.Add(current);
            _sheetGrid.CellStyle=cellStyle;
            _sheetGrid.Columns.Add(new DataGridCheckBoxColumn
            {
                Header = "Вывод",
                Binding = new WpfBinding("IsSelected") { Mode = BindingMode.OneWay },
                ElementStyle=CenteredCheckStyle(),
                Width = 70
            });
            _sheetGrid.Columns.Add(new DataGridTextColumn { Header = "Номер", Binding = new WpfBinding("Number"), ElementStyle=SheetTextStyle(true), IsReadOnly = true, Width = 74 });
            var nameStyle=SheetTextStyle(false);
            var wideNameStyle=new Style(typeof(TextBlock),nameStyle);
            wideNameStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.None));
            wideNameStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
            var nameColumn=new DataGridTextColumn { Header="Имя листа", Binding=new WpfBinding("Name"),
                ElementStyle=nameStyle, IsReadOnly=true, Width=new DataGridLength(1,DataGridLengthUnitType.Star) };
            _sheetGrid.Columns.Add(nameColumn);
            var sizeHeader=Caption(PageShape,new TextBlock{Text="Формат листа",FontWeight=FontWeights.SemiBold});
            _sheetGrid.Columns.Add(new DataGridTextColumn{Header=sizeHeader,Binding=new WpfBinding("SheetSize"),
                ElementStyle=SheetTextStyle(true),IsReadOnly=true,Width=150,CanUserSort=false});
            // Fit to the final arranged width in both modes, even after manual resizing.
            Action fitName=()=>{
                if(_closed||_previewLayoutAnimating||_sheetGrid.ActualWidth<=0)return;
                double available=Math.Floor(_sheetGrid.ActualWidth-SystemParameters.VerticalScrollBarWidth-12);
                if(available<320)return;
                double nameWidth=available-70-74-150;
                double[] widths={70,74,nameWidth,150};
                for(int i=0;i<widths.Length;i++){
                    var col=_sheetGrid.Columns[i];
                    if(!col.Width.IsAbsolute||Math.Abs(col.Width.Value-widths[i])>0.1)
                        col.Width=new DataGridLength(widths[i]);
                }
                var viewer=_sheetGrid.Template?.FindName("DG_ScrollViewer",_sheetGrid) as ScrollViewer;
                if(viewer!=null&&viewer.HorizontalOffset>0)viewer.ScrollToLeftEnd();
            };
            _sheetGrid.SizeChanged+=(sender,e)=>{if(e.WidthChanged)fitName();};
            _sheetGrid.Loaded+=delegate{fitName();};
            _sheetGrid.Items.GroupDescriptions.Add(new PropertyGroupDescription(nameof(PrintSheetItem.Tom)));
            _sheetGrid.GroupStyle.Add(TomGroups());
            _sheetGrid.PreviewMouseLeftButtonDown += (sender, e) =>
            {
                var row = ItemsControl.ContainerFromElement(_sheetGrid, e.OriginalSource as DependencyObject) as DataGridRow;
                if (row == null || e.ClickCount != 1) return;
                e.Handled = true;
                var cell=e.OriginalSource as DependencyObject;
                while(cell!=null&&!(cell is DataGridCell))cell=cell is FrameworkContentElement content?content.Parent:cell is Visual||cell is System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(cell):null;
                var gridCell=cell as DataGridCell;
                bool checkbox=gridCell!=null&&gridCell.Column.DisplayIndex==0;
                bool extend=(System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift)!=0;
                var clicked=(PrintSheetItem)row.Item;
                bool hitCheck=checkbox && gridCell.Content is CheckBox box &&
                    new System.Windows.Rect(box.RenderSize).Contains(e.GetPosition(box));
                if(extend || hitCheck)
                    ToggleSheet(clicked,extend);
                else
                {
                    _rangeAnchor=clicked;
                    _sheetGrid.SelectedItem=clicked;
                }
                _sheetGrid.Focus();
            };
            const double sheetRadius=11;
            var sheetFrame=new Border{
                CornerRadius=new CornerRadius(sheetRadius),
                BorderBrush=BrushFromHex("#CCD8EA"),BorderThickness=new Thickness(1),
                Background=Brushes.White,Child=_sheetGrid
            };
            // Clip the header and scrollbars to the inner edge of the frame on resize.
            _sheetGrid.SizeChanged+=(sender,args)=>{
                _sheetGrid.Clip=new System.Windows.Media.RectangleGeometry(
                    new System.Windows.Rect(args.NewSize),sheetRadius-1,sheetRadius-1);
            };
            WpfGrid.SetRow(sheetFrame,2);
            listPanel.Children.Add(sheetFrame);

            _previewTitle=new TextBlock{
                Text="Выберите лист",FontSize=15,FontWeight=FontWeights.SemiBold,
                Foreground=BrushFromHex("#17243A"),VerticalAlignment=VerticalAlignment.Center,
                TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap
            };
            _previewTitle.SetBinding(FrameworkElement.ToolTipProperty,new WpfBinding("Text"){Source=_previewTitle});
            var previewHeading=new DockPanel{VerticalAlignment=VerticalAlignment.Center};
            previewHeading.Children.Add(Glyph(PageShape,15));
            previewHeading.Children.Add(_previewTitle);
            var previewBorder=new Border{
                Background=BrushFromHex("#E9EEF5"),CornerRadius=new CornerRadius(0,0,10,10),
                Padding=new Thickness(8)
            };
            var previewPanel=SectionBody(previewHeading,previewBorder);
            var previewViewport=new Canvas{ClipToBounds=true};
            WpfGrid.SetColumn(previewViewport,2);
            main.Children.Add(previewViewport);previewViewport.Children.Add(previewPanel);
            _previewImage = new WpfImage { Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(_previewImage, BitmapScalingMode.HighQuality);
            previewBorder.Child = _previewImage;
            var gutter = new Border { Background = Brushes.Transparent };
            WpfGrid.SetColumn(gutter, 1);
            main.Children.Add(gutter);
            double previewFraction=_preferences.Preview?1:0;
            double transitionFrom=previewFraction,transitionTo=previewFraction,duration=PrintMotion.PreviewMs;
            var layoutClock=new Stopwatch();
            int layoutFrames=0;
            _previewLayoutTimer=new DispatcherTimer(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(16)};
            Action sizeSurface=()=>{
                double w=Math.Max(0,(main.ActualWidth-12)*.5);
                double h=main.ActualHeight;
                if(w>0&&(!previewPanel.Width.Equals(w)))previewPanel.Width=w;
                if(h>0&&(!previewPanel.Height.Equals(h)))previewPanel.Height=h;
            };
            main.SizeChanged+=delegate{sizeSurface();};
            Action<double> applyLayout=value=>{
                previewFraction=value;
                main.ColumnDefinitions[1].Width=new GridLength(12*value);
                main.ColumnDefinitions[2].Width=value>0?new GridLength(PrintMotion.PreviewStar(value),GridUnitType.Star):new GridLength(0);
                // Keep the sliding sheet readable until it moves out of view.
                previewPanel.Opacity=.80+.20*value;
                sizeSurface();
            };
            Action<bool,bool> finishLayout=(enabled,request)=>{
                _previewLayoutTimer.Stop();
                if(_previewLayoutAnimating)PrintPdfStore.Log("MOTION PREVIEW END show="+enabled+" frames="+layoutFrames+" elapsedMs="+layoutClock.ElapsedMilliseconds);
                _previewLayoutAnimating=false;
                applyLayout(enabled?1:0);
                previewViewport.Visibility=gutter.Visibility=enabled?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
                nameColumn.ElementStyle=enabled?nameStyle:wideNameStyle;
                if(!enabled)_previewImage.Source=null;
                fitName();
                Dispatcher.BeginInvoke(fitName,DispatcherPriority.Loaded);
                if(enabled&&request)RequestPreview(true);
            };
            _previewLayoutTimer.Tick+=delegate{
                if(_closed){_previewLayoutTimer.Stop();return;}
                if(_closing){finishLayout(_previewCheck.IsChecked==true,false);return;}
                layoutFrames++;
                double t=Math.Min(1,layoutClock.Elapsed.TotalMilliseconds/duration);
                applyLayout(transitionFrom+(transitionTo-transitionFrom)*PrintMotion.Ease(t));
                if(t>=1)finishLayout(transitionTo>0,true);
            };
            Action<bool> slidePreview=enabled=>{
                _previewLayoutTimer.Stop();
                StopPreview(); // No synchronous Revit graphics export during the slide.
                if(!IsLoaded){
                    PrintPdfStore.Log("MOTION PREVIEW SKIP window not loaded");
                    finishLayout(enabled,true);return;
                }
                _previewLayoutAnimating=true;
                previewViewport.Visibility=gutter.Visibility=System.Windows.Visibility.Visible;
                // WPF's star column follows the moving table width without a
                // new manual column-size pass at every animation tick.
                nameColumn.ElementStyle=nameStyle;
                nameColumn.Width=new DataGridLength(1,DataGridLengthUnitType.Star);
                if(enabled){
                    var previewItem=_sheetGrid.SelectedItem as PrintSheetItem;
                    _previewTitle.Text=previewItem?.DisplayName??"Выберите лист";
                    _previewImage.Source=previewItem!=null&&_previewCache.TryGet(previewItem.UniqueId,out var cached)?cached:null;
                }
                transitionFrom=previewFraction;transitionTo=enabled?1:0;
                if(Math.Abs(transitionTo-transitionFrom)<.001){finishLayout(enabled,true);return;}
                duration=Math.Max(180,PrintMotion.PreviewMs*Math.Abs(transitionTo-transitionFrom));
                layoutFrames=0;
                PrintPdfStore.Log("MOTION PREVIEW BEGIN show="+enabled+" ms="+duration+" systemClientAnimation="+SystemParameters.ClientAreaAnimation);
                layoutClock.Restart();
                _previewLayoutTimer.Start();
            };
            _previewCheck.Checked+=delegate{_preferences.Preview=true;_preferences.Save();slidePreview(true);};
            _previewCheck.Unchecked+=delegate{_preferences.Preview=false;_preferences.Save();slidePreview(false);};
            finishLayout(_preferences.Preview,false);

            var footer = new WpfGrid { Margin = new Thickness(0, 12, 0, 0) };
            footer.Children.Add(new Border{Height=1,VerticalAlignment=VerticalAlignment.Top,Background=BrushFromHex("#CCD8EA"),Margin=new Thickness(0,-6,0,0)});
            WpfGrid.SetColumnSpan(footer.Children[0],2);
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            WpfGrid.SetRow(footer, 3);
            root.Children.Add(footer);
            _status = new TextBlock
            {
                Text = "Найдено листов: " + _sheets.Count + ". Выбери лист для предпросмотра.",
                Foreground = BrushFromHex("#64748B"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 12, 0)
            };
            var statusPanel=new StackPanel();
            _progress=new ProgressBar{Height=5,Minimum=0,Maximum=1,Visibility=System.Windows.Visibility.Collapsed,Margin=new Thickness(0,0,12,4)};
            statusPanel.Children.Add(_progress);statusPanel.Children.Add(_status);WpfGrid.SetColumn(statusPanel,0);footer.Children.Add(statusPanel);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            WpfGrid.SetColumn(actions, 1);
            footer.Children.Add(actions);
            _pdfFormatCheck = new CheckBox { Content = "PDF", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            _editableFormatsCheck = new CheckBox { IsChecked = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0),
                ToolTip="Включить экспорт редактируемых форматов" };
            System.Windows.Automation.AutomationProperties.SetName(_editableFormatsCheck,"Экспорт редактируемых форматов");
            _editableSettingsButton=new Button { Content="Ред. форматы", Height=28, MinHeight=0, MinWidth=0,
                Padding=new Thickness(3,0,3,0), Margin=new Thickness(0,0,12,0), VerticalAlignment=VerticalAlignment.Center,
                Background=Brushes.Transparent, BorderBrush=Brushes.Transparent, BorderThickness=new Thickness(0),
                Cursor=System.Windows.Input.Cursors.Hand };
            _editableSettingsButton.ToolTip="Выбрать и включить DWG или DXF";
            _editableSettingsButton.Click+=delegate{if(ConfigureEditableFormats())_editableFormatsCheck.IsChecked=true;UpdateModeControls();};
            actions.Children.Add(_pdfFormatCheck);
            actions.Children.Add(_editableFormatsCheck);actions.Children.Add(_editableSettingsButton);
            _exportButton = CreateButton("Экспортировать", true);
            _exportButton.MinWidth=176;
            _exportButton.Click += delegate {
                if(_busy){
                    if(_waitingForFile){
                        _handler.CancelRemaining();
                        WaitingControls(false);
                        _status.Text="Останавливаю ожидание PDF и оставшиеся задания…";
                    }
                    return;
                }
                ExportSheets(0);
            };
            actions.Children.Add(_exportButton);
            _pdfFormatCheck.Checked += delegate { UpdateModeControls(); };
            _pdfFormatCheck.Unchecked += delegate { _updateModeCheck.IsChecked = false; UpdateModeControls(); };
            _editableFormatsCheck.Checked += delegate { UpdateModeControls(); };
            _editableFormatsCheck.Unchecked += delegate { UpdateModeControls(); };
            _updateModeCheck.Checked += delegate { UpdateModeControls(); };
            _updateModeCheck.Unchecked += delegate { UpdateModeControls(); };
            _combinePdfCheck.Checked += delegate { UpdateModeControls(); };
            _combinePdfCheck.Unchecked += delegate { UpdateModeControls(); };

            _sheetGrid.SelectionChanged += delegate { if (!_changingTom) RequestPreview(false); };
            _tomFilter.SelectionChanged += delegate {
                _changingTom = true;
                try {
                    _rangeAnchor = null;
                    var previous = _sheetGrid.SelectedItem as PrintSheetItem;
                    var view = CollectionViewSource.GetDefaultView(_sheets);
                    view.Filter = item => item is PrintSheetItem && InSelectedTom((PrintSheetItem)item);
                    _sheetGrid.SelectedItem = previous != null && InSelectedTom(previous) ? previous : null;
                    if (_sheetGrid.SelectedItem == null && _sheetGrid.Items.Count > 0) _sheetGrid.SelectedIndex = 0;

                } finally { _changingTom = false; }
                UpdateSelectedCount();
                RequestPreview(false);
            };
            Loaded += delegate
            {
                if (_sheets.Count > 0)
                {
                    _sheetGrid.SelectedIndex = 0;
                    RequestPreview(false);
                }
                UpdateModeControls();
                UpdateSelectedCount();
                LoadPrinterPapers(true);
            };
            _printerCombo.SelectionChanged+=delegate{LoadPrinterPapers(false);};
            _revitApplication.DocumentChanged+=OnModelChanged;
            _revitApplication.DocumentSaved+=OnSaved;
            _revitApplication.DocumentSavedAs+=OnSavedAs;
            _uiApplication.ViewActivated+=OnViewActivated;
            Closing+=(sender,args)=>{if(_eventsDetached)return;args.Cancel=true;
                if(_busy){if(_preparingPdf)_cancelPreparation=true;else _handler.CancelRemaining();_status.Text="Дождитесь завершения текущего задания, оставшиеся отменяются.";return;}
                RequestClose();
            };
            Closed+=delegate{_bandTimer.Stop();_closed=true;_batchTimer.Stop();_previewLayoutTimer?.Stop();StopPreview();ResetImages();SavePreferences();};
            UpdateModeControls();
        }

        internal bool IsForDocument(Document document)
        {
            if (document == null || _document == null) return false;
            return document.Equals(_document);
        }

        private static Brush BrushFromHex(string hex)
        {
            return new SolidColorBrush((WpfColor)WpfColorConverter.ConvertFromString(hex));
        }

        private static WpfComboBox CreateCombo()
        {
            return new WpfComboBox
            {
                Height = 32,
                MinWidth = 120,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 3, 10, 0)
            };
        }

        private static Button CreateButton(string text, bool primary)
        {
            var button = new Button
            {
                Content = text,
                Height = 34,
                MinWidth = 76,
                Padding = new Thickness(12, 0, 12, 0),
                FontWeight = FontWeights.SemiBold,
                Background = primary ? BrushFromHex("#245EA6") : Brushes.White,
                Foreground = primary ? Brushes.White : BrushFromHex("#17243A"),
                BorderBrush = primary ? BrushFromHex("#245EA6") : BrushFromHex("#CBD5E1"),
                BorderThickness = new Thickness(1)
            };
            return button;
        }

        private static void AddSetting(WpfGrid parent, int column, int row, string label, UIElement control)
        {
            var stack = new StackPanel { Margin = new Thickness(3, 0, 3, 6) };
            if(control is FrameworkElement input)input.Margin=new Thickness(0,3,0,0);
            stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = BrushFromHex("#64748B") });
            stack.Children.Add(control);
            WpfGrid.SetColumn(stack, column);
            WpfGrid.SetRow(stack, row);
            parent.Children.Add(stack);
        }

        private void UpdateModeControls()
        {
            _printerCombo.IsEnabled = !_busy && _printerCombo.Items.Count > 0;
            _paperCombo.IsEnabled=!_busy&&!_papersLoading;
            bool pdf = _pdfFormatCheck.IsChecked == true;
            bool editable = _editableFormatsCheck.IsChecked==true&&(_preferences.EditableDwg||_preferences.EditableDxf);
            bool update = pdf && _updateModeCheck.IsChecked == true;
            _pdfFormatCheck.IsEnabled = !_busy;
            _editableFormatsCheck.IsEnabled = !_busy;_editableSettingsButton.IsEnabled=!_busy;
            _updateModeCheck.IsEnabled = !_busy && pdf;
            _combinePdfCheck.IsEnabled = !_busy && pdf && !update;
            _exportButton.IsEnabled = _waitingForFile || (!_busy && _activeDocument && (pdf || editable));
            _colorCombo.IsEnabled = !_busy;
        }

        private void ToggleSheet(PrintSheetItem sheet, bool extend = false)
        {
            var order=VisibleSheets();
            bool backwards=extend&&order.IndexOf(_rangeAnchor)>order.IndexOf(sheet);
            bool rangeApplied=extend&&PrintJobRules.ToggleRange(order,_rangeAnchor,sheet,entry=>entry.IsSelected,(entry,mark)=>entry.IsSelected=mark);
            if(!rangeApplied)
            {
                sheet.IsSelected = !sheet.IsSelected;
                _rangeAnchor = sheet;
            }
            UpdateSelectedCount(true,backwards);
        }

        private List<PrintSheetItem> VisibleSheets()
        {
            // Groups are rendered together even when sorting by a different column.
            var result=new List<PrintSheetItem>();
            void Append(System.Collections.IEnumerable items)
            {
                foreach(var item in items)
                    if(item is CollectionViewGroup group)Append(group.Items);
                    else if(item is PrintSheetItem sheet)result.Add(sheet);
            }
            if(_sheetGrid.Items.Groups!=null)Append(_sheetGrid.Items.Groups);
            else Append(_sheetGrid.Items);
            return result;
        }

        private void SetAllSelected(bool value)
        {
            _rangeAnchor = null;
            foreach (PrintSheetItem sheet in _sheets.Where(InSelectedTom)) sheet.IsSelected = value;
            UpdateSelectedCount(true);
        }

        private bool InSelectedTom(PrintSheetItem sheet)
        {
            return _tomFilter.SelectedIndex <= 0 || string.Equals(sheet.Tom, _tomFilter.SelectedItem as string, StringComparison.Ordinal);
        }

        private List<PrintSheetItem> SelectedForOutput()
        {
            return _sheets.Where(x => x.IsSelected && InSelectedTom(x)).ToList();
        }

        private void UpdateSelectedCount(bool animate=false,bool backwards=false)
        {
            if(_busy&&animate)_selectionEdited=true;
            RefreshBands(animate,backwards);
            if (_busy) return;
            int count = SelectedForOutput().Count;
            int hidden = _sheets.Count(x => x.IsSelected) - count;
            _status.Text = "Выбрано листов: " + count + " из " + _sheets.Count(InSelectedTom) + "." + (hidden > 0 ? " Скрытых отмеченных: " + hidden + "." : "");
        }

        private void OnViewActivated(object sender,Autodesk.Revit.UI.Events.ViewActivatedEventArgs args){
            bool active=args.Document!=null&&args.Document.Equals(_document);
            if(active==_activeDocument)return;_activeDocument=active;
            Dispatcher.BeginInvoke(new Action(()=>{
                if(_closed)return;StopPreview();ResetImages();_previewImage.Source=null;UpdateModeControls();
                if(_activeDocument)RequestPreview(true);
                else _previewTitle.Text="Активен другой проект";
            }),DispatcherPriority.Send);
        }
        private void DetachEvents(){
            if(_eventsDetached)return;
            _revitApplication.DocumentSaved-=OnSaved;
            _revitApplication.DocumentSavedAs-=OnSavedAs;
            _revitApplication.DocumentChanged-=OnModelChanged;_uiApplication.ViewActivated-=OnViewActivated;_eventsDetached=true;
        }
        private void RequestClose(){
            if(_closing)return;_closing=true;StopPreview();IsEnabled=false;
            _handler.QueueCleanup(DetachEvents,result=>Dispatcher.BeginInvoke(new Action(()=>{
                if(_closed)return;
                if(result.Success)Close();
                else{_closing=false;IsEnabled=true;_status.Text="Не удалось закрыть окно: "+result.Message;}
            }),DispatcherPriority.Normal));
            try{var raised=_externalEvent.Raise();if(raised==ExternalEventRequest.Denied||raised==ExternalEventRequest.TimedOut)throw new InvalidOperationException("Revit занят.");}
            catch(Exception ex){_handler.CancelPending();_closing=false;IsEnabled=true;_status.Text=ex.Message;}
        }
        private readonly DispatcherTimer _warmTimer=new DispatcherTimer(DispatcherPriority.ApplicationIdle){Interval=TimeSpan.FromMilliseconds(350)};
        private readonly HashSet<string> _attempted=new HashSet<string>();
        private readonly Dictionary<string,string> _files=new Dictionary<string,string>();
        private string _revision;
        private int _writes;
        private const long DiskLimit=2147483648L;
        private static string Stamp(Document doc){
            if(doc.IsModified||string.IsNullOrEmpty(doc.PathName))return null;
            var v=Document.GetDocumentVersion(doc);
            return doc.PathName+"|"+v.VersionGUID+"|"+v.NumberOfSaves;
        }
        private string SavedRevision(){
            try{
                var id=Stamp(_document);
                if(id==null)return null;
                var parts=new List<string>{_document.Application.VersionNumber,id};
                foreach(RevitLinkInstance link in new FilteredElementCollector(_document).OfClass(typeof(RevitLinkInstance))){
                    var other=link.GetLinkDocument();
                    var stamp=other==null?"unloaded":Stamp(other);
                    if(stamp==null)return null;
                    parts.Add(link.UniqueId+"|"+stamp);
                }
                return PrintImageStore.Hash(string.Join("\n",parts));
            }catch(Exception ex){PrintPdfStore.Log("PREVIEW SESSION "+ex.Message);return null;}
        }
        private static void TrimDisk(){
            try{PrintImageStore.Trim(PrintImageStore.Root,DiskLimit);}
            catch(Exception ex){PrintPdfStore.Log("PREVIEW TRIM "+ex.Message);}
        }
        private bool CanPreview(){
            return !_closed&&!_closing&&_activeDocument&&!_busy&&!_previewLayoutAnimating&&_previewCheck.IsChecked==true;
        }
        private void ResetImages(){
            _previewCache.Clear();
            _attempted.Clear();
            _files.Clear();
        }
        private void StopPreview(){_warmTimer.Stop();_previewTimer.Stop();_previewVersion++;_handler.CancelPreview();}
        private void OnSaved(object sender,DocumentSavedEventArgs args){
            CommitRevision(args.Document);
        }
        private void OnSavedAs(object sender,DocumentSavedAsEventArgs args){
            CommitRevision(args.Document);
        }
        private void CommitRevision(Document doc){
            if(_closed||!doc.Equals(_document))return;
            var saved=SavedRevision();
            if(saved==null||saved==_revision)return;
            _revision=saved;
            var copies=_files.ToArray();
            Task.Run(()=>{
                foreach(var pair in copies){
                    try{PrintImageStore.CopyAtomic(pair.Value,PrintImageStore.FileFor(saved,pair.Key));}
                    catch(Exception ex){PrintPdfStore.Log("PREVIEW SAVE "+ex.Message);}
                }
                TrimDisk();
            });
        }
        private void OnModelChanged(object sender,DocumentChangedEventArgs args){
            if(_closed||_closing)return;
            var doc=args.GetDocument();
            if(!doc.Equals(_document)&&!doc.IsLinked)return;
            var affected=new HashSet<string>();
            bool all=!doc.Equals(_document)||args.GetDeletedElementIds().Count!=0;
            try{
                if(!all)foreach(var id in args.GetAddedElementIds().Concat(args.GetModifiedElementIds())){
                    var element=doc.GetElement(id);
                    if(element==null||!element.ViewSpecific){all=true;break;}
                    var owner=doc.GetElement(element.OwnerViewId) as ViewSheet;
                    if(owner==null){all=true;break;}
                    affected.Add(owner.UniqueId);
                }
            }catch{all=true;}
            if(!all&&affected.Count==0)return;
            _revision=null;
            StopPreview();
            if(all)ResetImages();
            else foreach(var key in affected){
                _files.Remove(key);_attempted.Remove(key);_previewCache.Remove(key);
            }
            PrintPdfStore.Log("PREVIEW INVALIDATE "+(all?"all":affected.Count.ToString()));
            Dispatcher.BeginInvoke(new Action(()=>{if(CanPreview())RequestPreview(true);}),DispatcherPriority.Send);
        }
        private void WarmNext(){
            _warmTimer.Stop();
            if(!CanPreview()||_previewTimer.IsEnabled||!IsVisible||WindowState==System.Windows.WindowState.Minimized)return;
            var rows=VisibleSheets();
            var active=_sheetGrid.SelectedItem as PrintSheetItem;
            if(active==null)return;
            // Neighbours may only read cached images. Only the active sheet may request Revit.
            foreach(var neighbour in PrintJobRules.Neighbours(rows,active).Take(4)){
                var key=neighbour.UniqueId;
                if(_previewCache.TryGet(key,out var cached))continue;
                if(!_files.ContainsKey(key)&&(_revision==null||_attempted.Contains(key)))continue;
                ReadOrQueue(neighbour,true);
                return;
            }
        }
        private void RequestPreview(bool force){
            StopPreview();
            if(!CanPreview())return;
            var item=_sheetGrid.SelectedItem as PrintSheetItem;
            if(item==null){_warmTimer.Start();_previewImage.Source=null;_previewTitle.Text="Выберите лист";return;}
            _previewTitle.Text=item.DisplayName;
            var sw=Stopwatch.StartNew();
            if(_previewCache.TryGet(item.UniqueId,out var cached)){
                _previewImage.Source=cached;
                _warmTimer.Start();
                PrintPdfStore.Log("PREVIEW RAM "+item.Number+" ms="+sw.Elapsed.TotalMilliseconds.ToString("F2"));return;
            }
            _previewImage.Source=null;
            ReadOrQueue(item,false);
        }
        private void ReadOrQueue(PrintSheetItem item,bool warm){
            var key=item.UniqueId;
            if(!_files.TryGetValue(key,out var path)&&_revision!=null)
                path=PrintImageStore.FileFor(_revision,key);
            if(path==null){Miss(item,warm);return;}
            DecodePreview(path,item,_previewVersion,warm,true,null,null);
        }
        private void Miss(PrintSheetItem item,bool warm){
            if(!warm){_previewTimer.Start();return;}
            _attempted.Add(item.UniqueId);
            _warmTimer.Start();
        }
        private void StartPreview(){
            var item=_sheetGrid.SelectedItem as PrintSheetItem;
            if(CanPreview()&&item!=null)ExportPreview(item);
        }
        private void ExportPreview(PrintSheetItem item){
            var version=_previewVersion;
            var revision=_revision;
            PrintPdfStore.Log("PREVIEW MISS "+item.Number);
            _handler.QueuePreview(item.Id,result=>DecodePreview(result?.PreviewPath,item,version,false,false,result?.Message,revision));
            try{
                var raised=_externalEvent.Raise();
                if(raised==ExternalEventRequest.Denied||raised==ExternalEventRequest.TimedOut)
                    throw new InvalidOperationException("Revit занят.");
            }catch(Exception ex){
                _handler.CancelPreview();
                _previewTitle.Text="Предпросмотр: "+ex.Message;
                _warmTimer.Start();
            }
        }
        private void DecodePreview(string file,PrintSheetItem item,long version,bool warm,bool disk,string error,string revision){
            string key=item.UniqueId;
            var sw=Stopwatch.StartNew();
            var destination=disk?file:PrintImageStore.FileFor(revision??Guid.NewGuid().ToString("N"),key);
            Task.Run(()=>{
                BitmapSource image=null;
                bool stored=disk;
                try{
                    if(!string.IsNullOrEmpty(file)&&File.Exists(file)){
                        using(var stream=File.OpenRead(file)){
                            var bitmap=new BitmapImage();
                            bitmap.BeginInit();
                            bitmap.CacheOption=BitmapCacheOption.OnLoad;
                            bitmap.StreamSource=stream;
                            bitmap.EndInit();
                            bitmap.Freeze();
                            image=bitmap;
                        }
                        if(!disk){
                            PrintImageStore.CopyAtomic(file,destination);
                            stored=true;
                            if(System.Threading.Interlocked.Increment(ref _writes)%16==0)Task.Run(TrimDisk);
                        }
                    }
                }catch(Exception ex){
                    error=ex.Message;
                    if(disk&&(ex is FileFormatException||ex is NotSupportedException))
                        try{File.Delete(file);}catch(IOException){}catch(UnauthorizedAccessException){}
                    PrintPdfStore.Log("PREVIEW CACHE ERROR "+ex.Message);
                }finally{
                    if(!disk&&!string.IsNullOrEmpty(file))try{
                        var dir=Path.GetDirectoryName(file);
                        if(Path.GetFileName(dir).StartsWith("MaxTools-preview-",StringComparison.Ordinal))Directory.Delete(dir,true);
                    }catch(Exception ex){PrintPdfStore.Log("PREVIEW CLEAN "+ex.Message);}
                }
                Dispatcher.BeginInvoke(new Action(()=>{
                    if(!CanPreview()||version!=_previewVersion)return;
                    if(image!=null){
                        if(stored)_files[key]=destination;
                        _attempted.Add(key);
                        if(!warm||PrintJobRules.Neighbours(VisibleSheets(),_sheetGrid.SelectedItem as PrintSheetItem).Take(4).Contains(item))
                            _previewCache.Put(key,image);
                        if(!warm)_previewImage.Source=image;
                        PrintPdfStore.Log("PREVIEW "+(disk?"SSD":"DECODE")+" "+item.Number+" ms="+sw.ElapsedMilliseconds+" warm="+warm);
                    }else if(disk){
                        _files.Remove(key);
                        Miss(item,warm);return;
                    }else{
                        _attempted.Add(key);
                        if(!warm)_previewTitle.Text="Предпросмотр: "+error;
                    }
                    _warmTimer.Start();
                }),DispatcherPriority.Background);
            });
        }
        private async void LoadPrinterPapers(bool restore){
            int version=++_paperReadVersion;string printer=_printerCombo.SelectedItem as string;
            var paperClock=Stopwatch.StartNew();PrintPdfStore.Log("WINDOW PAPER LOAD BEGIN printer="+printer);
            _papersLoading=true;_papers=new List<PrintPaper>();_paperCombo.Items.Clear();_paperCombo.Items.Add("Авто — формат листа");_paperCombo.SelectedIndex=0;UpdateModeControls();
            try{
                IList<PrintPaper> papers;
                if(!_paperCache.TryGetValue(printer??"",out papers)){
                    papers=await Task.Run(()=>PrintPreferences.ReadPapers(printer));
                    if(!_closed)_paperCache[printer??""]=papers;
                }
                if(_closed||version!=_paperReadVersion)return;
                _papers=papers;
                PrintPdfStore.Log("WINDOW PAPER LOAD END printer="+printer+" count="+papers.Count+" ms="+paperClock.ElapsedMilliseconds+" papers="+string.Join("; ",papers.Select(p=>p.ToString())));
                foreach(var paper in papers)_paperCombo.Items.Add(paper);
                if(restore){var match=papers.FirstOrDefault(x=>x.Name==_preferences.Paper);if(match!=null)_paperCombo.SelectedItem=match;}
            }catch(Exception ex){if(!_closed&&version==_paperReadVersion)_status.Text=ex.Message;PrintPdfStore.Log("PRINTER PAPERS "+ex);}
            finally{if(!_closed&&version==_paperReadVersion){_papersLoading=false;UpdateModeControls();}}
        }
        private void SavePreferences(){
            if(_printerCombo.SelectedItem is string chosenPrinter)_preferences.Printer=chosenPrinter;_preferences.Paper=PaperName??"";
            _preferences.DwgColor=0;_preferences.Preview=_previewCheck.IsChecked==true;
            _preferences.Color=_colorCombo.SelectedIndex==0;_preferences.Combine=_combinePdfCheck.IsChecked==true;
            _preferences.EditableFolder=_editableFolderBox.Text.Trim();_preferences.Save();
        }
        private void ResumeBatch(){
            // The periodic pump runs only when the handler reports ready work.
            // No re-entrant Raise from a nested driver dialog or the executing event.
            Dispatcher.BeginInvoke(new Action(()=>{if(_closed||!_busy||_preparingPdf)return;
                if(!_batchTimer.IsEnabled)_batchTimer.Start();
                if(_handler.OutputReady)RaiseExternalEvent();}),DispatcherPriority.Background);
        }
        private void BatchProgress(int done,int total,string caption){
            WaitingControls(_handler.WaitingForPdf);
            _progress.Maximum=Math.Max(1,total);_progress.Value=done;_status.Text=caption;
        }
        private bool ConfirmPaper(){
            if(PaperName==null)return true;
            return MessageBox.Show(this,"Выбран ручной формат "+PaperName+". Он применяется ко всем подходящим листам, масштаб останется 100%. Если лист не помещается, Revit и драйвер определят результат печати. Проверьте формат и края. Продолжить?","MaxToolsPrint",MessageBoxButton.YesNo,MessageBoxImage.Warning)==MessageBoxResult.Yes;
        }

        private void BrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "Выбери папку для экспорта PDF";
                dialog.ShowNewFolderButton = true;
                if (Directory.Exists(_folderBox.Text)) dialog.SelectedPath = _folderBox.Text;
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    { _folderBox.Text = dialog.SelectedPath; PrintPdfStore.RememberFolder(_folderBox.Text); }
            }
        }

        private void ExportSheets(int mode)
        {
            List<PrintSheetItem> selected = SelectedForOutput();
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "Отметь галочками листы, которые нужно вывести.", "MaxTools — печать", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            bool pdf=_pdfFormatCheck.IsChecked==true, editable=_editableFormatsCheck.IsChecked==true;
            bool dwg=editable&&_preferences.EditableDwg,dxf=editable&&_preferences.EditableDxf;
            string formats=PrintJobRules.OutputFormats(pdf,editable,dwg,dxf);
            PrintPdfStore.Log("EXPORT FORMATS selected="+formats+" editable="+editable+" dwg="+dwg+" dxf="+dxf);
            if(string.IsNullOrEmpty(formats))return;
            int action=ConfirmExport(selected,formats,pdf,dwg||dxf);
            if(action==0)return;
            if(action==2){PrintSelectedSheets(selected);return;}
            if(pdf&&string.IsNullOrWhiteSpace(_printerCombo.SelectedItem as string)){
                MessageBox.Show(this,"Выбери установленный принтер.","MaxTools — печать",MessageBoxButton.OK,MessageBoxImage.Warning);return;
            }
            if(pdf&&!ConfirmPaper())return;
            if(pdf&&_updateModeCheck.IsChecked==true){UpdateExistingPdf(dwg,dxf);return;}
            _lastOutputMode=0;
            if(pdf)PrintPdfStore.RememberFolder(_folderBox.Text);
            SetBusy(true,"Передаю листы в Revit…");
            _handler.QueueExport(formats,selected.Select(x=>x.Id).ToList(),_folderBox.Text,
                _printerCombo.SelectedItem as string,DwgSetupName,_colorCombo.SelectedIndex==0,
                pdf&&_combinePdfCheck.IsChecked==true,OnExternalEventCompleted,true,DwgColor,PaperName,
                _papers.ToList(),ResumeBatch,BatchProgress,_preferences.EditableFolder);
            RaiseExternalEvent();
        }

        private static Style SheetTextStyle(bool center)
        {
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(8,0,8,0)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            if(center)style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty,TextAlignment.Center));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new WpfBinding("Text"){RelativeSource=new RelativeSource(RelativeSourceMode.Self)}));
            return style;
        }
        private Style CenteredCheckStyle()
        {
            var style=new Style(typeof(CheckBox),Resources[typeof(CheckBox)] as Style);
            style.Setters.Add(new Setter(UIElement.IsHitTestVisibleProperty,false));
            style.Setters.Add(new Setter(UIElement.FocusableProperty,false));
            style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
            style.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center));
            return style;
        }
        private WpfTextBox AddFolderPicker(System.Windows.Controls.Panel panel,string caption,string initial)
        {
            panel.Children.Add(new TextBlock{Text=caption,Margin=new Thickness(0,0,0,4)});
            var row=new DockPanel{Margin=new Thickness(0,0,0,7)};
            var box=new WpfTextBox{Text=initial??"",Height=31,VerticalContentAlignment=VerticalAlignment.Center};
            var browse=CreateButton("Обзор…",false);Decorate(browse,FolderShape);browse.Height=32;browse.Margin=new Thickness(8,0,0,0);
            DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);var pathField=new WpfGrid();pathField.Children.Add(box);FolderIcon(pathField,box);row.Children.Add(pathField);panel.Children.Add(row);
            browse.Click+=delegate{
                using(var picker=new System.Windows.Forms.FolderBrowserDialog{Description=caption,ShowNewFolderButton=true}){
                    if(Directory.Exists(box.Text))picker.SelectedPath=box.Text;
                    if(picker.ShowDialog()==System.Windows.Forms.DialogResult.OK)box.Text=picker.SelectedPath;
                }
            };
            return box;
        }
        private bool ConfigureEditableFormats()
        {
            var dialog=new MaxToolsPrint.Shared.MaxToolsWindow(true){Owner=this,Title="Редактируемые форматы",Width=540,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,FontFamily=FontFamily,FontSize=FontSize};
            var panel=new StackPanel{Margin=new Thickness(16)};dialog.Content=panel;
            var options=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,16)};
            var dwg=new CheckBox{Content="DWG",IsChecked=_preferences.EditableDwg,Margin=new Thickness(0,0,24,0)};
            var dxf=new CheckBox{Content="DXF",IsChecked=_preferences.EditableDxf};
            options.Children.Add(dwg);options.Children.Add(dxf);panel.Children.Add(options);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            var cancel=CreateButton("Отмена",false);cancel.IsCancel=true;buttons.Children.Add(cancel);
            var ok=CreateButton("Сохранить",true);ok.IsDefault=true;ok.Margin=new Thickness(8,0,0,0);buttons.Children.Add(ok);panel.Children.Add(buttons);
            ok.Click+=delegate{
                if(dwg.IsChecked!=true&&dxf.IsChecked!=true){MessageBox.Show(dialog,"Выбери хотя бы один формат.");return;}
                dialog.DialogResult=true;
            };
            if(dialog.ShowDialog()!=true)return false;
            _preferences.EditableDwg=dwg.IsChecked==true;_preferences.EditableDxf=dxf.IsChecked==true;
            SavePreferences();
            _editableFormatsCheck.ToolTip=PrintJobRules.OutputFormats(false,true,_preferences.EditableDwg,_preferences.EditableDxf);
            return true;
        }

        private void PrintSelectedSheets(IList<PrintSheetItem> selected)
        {
            // The device is chosen for this print operation, independently of the PDF export printer.
            var dialog=new MaxToolsPrint.Shared.MaxToolsWindow(true){Owner=this,Title="Выбор принтера",Width=540,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,FontFamily=FontFamily,FontSize=FontSize};
            var panel=new StackPanel{Margin=new Thickness(16)};
            dialog.Content=panel;
            panel.Children.Add(new TextBlock{Text="Листов для печати: "+selected.Count,Margin=new Thickness(0,0,0,10)});
            var devices=CreateCombo();devices.Margin=new Thickness(0,4,0,10);
            try{foreach(string installed in PrinterSettings.InstalledPrinters)if(!PrintJobRules.IsKnownPdfQueue(installed)&&!installed.StartsWith("Microsoft XPS Document Writer",StringComparison.OrdinalIgnoreCase)&&!string.Equals(installed,"Fax",StringComparison.OrdinalIgnoreCase))devices.Items.Add(installed);}
            catch(Exception ex){MessageBox.Show(this,"Не удалось получить список принтеров: "+ex.Message);return;}
            if(devices.Items.Count==0){MessageBox.Show(this,"Не найден физический принтер Windows.","MaxTools — печать");return;}
            try{devices.SelectedItem=new PrinterSettings().PrinterName;}catch{}
            if(devices.SelectedIndex<0&&devices.Items.Count>0)devices.SelectedIndex=0;
            panel.Children.Add(new TextBlock{Text="Принтер Windows"});
            panel.Children.Add(devices);
            var paperInfo=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};
            string SelectedDevicePaper()=>string.Equals(devices.SelectedItem as string,_printerCombo.SelectedItem as string,StringComparison.OrdinalIgnoreCase)?PaperName:null;
            Action showPaper=()=>paperInfo.Text="Бумага: "+(SelectedDevicePaper()??"автоматически по формату листа")+". Масштаб: 100%.";
            devices.SelectionChanged+=delegate{showPaper();};showPaper();panel.Children.Add(paperInfo);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            var cancel=CreateButton("Отмена",false);cancel.IsCancel=true;buttons.Children.Add(cancel);
            var submit=CreateButton("Печать",true);submit.IsDefault=true;submit.Margin=new Thickness(8,0,0,0);submit.IsEnabled=devices.Items.Count>0;
            submit.Click+=delegate{if(devices.SelectedItem!=null)dialog.DialogResult=true;};
            buttons.Children.Add(submit);panel.Children.Add(buttons);
            if(dialog.ShowDialog()!=true)return;
            var printer=devices.SelectedItem as string;var paperName=SelectedDevicePaper();bool color=_colorCombo.SelectedIndex==0;
            _lastOutputMode=2;SetBusy(true,"Передаю листы в Revit…");
            try{
                var papers=string.Equals(printer,_printerCombo.SelectedItem as string,StringComparison.OrdinalIgnoreCase)?_papers.ToList():_paperCache.TryGetValue(printer,out var cached)?cached.ToList():new List<PrintPaper>();
                if(_closed)return;
                if(!_activeDocument)throw new InvalidOperationException("Вернитесь в исходный документ Revit.");
                _preparingPdf=false;
                _handler.QueueExport("Принтер",selected.Select(x=>x.Id).ToList(),_folderBox.Text,printer,DwgSetupName,color,false,OnExternalEventCompleted,false,DwgColor,paperName,papers.ToList(),ResumeBatch,BatchProgress);
                RaiseExternalEvent();
            }catch(Exception ex){if(!_closed){SetBusy(false,ex.Message);MessageBox.Show(this,ex.Message,"MaxTools — печать",MessageBoxButton.OK,MessageBoxImage.Warning);}}
            finally{_preparingPdf=false;}
        }

        // Returns 0 (cancel), 1 (export files), 2 (device print).
        private int ConfirmExport(IList<PrintSheetItem> selected,string format,bool pdf,bool editable)
        {
            var dialog=new ConfirmationWindow{Owner=this,AlgorithmLogPath=PrintPdfStore.LogPath,Title="Подтверждение экспорта",Width=940,Height=690,
                MinWidth=720,MinHeight=590,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                FontFamily=FontFamily,FontSize=FontSize,Background=Background,Foreground=Foreground,UseLayoutRounding=true};
            var panel=new DockPanel{Margin=new Thickness(16)};dialog.Content=panel;
            var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
            dialog.Heading.Children.Add(Caption(PageShape,new TextBlock{Text=dialog.Title,FontSize=23,FontWeight=FontWeights.SemiBold}));
            header.Children.Add(dialog.Heading);
            var summary=new WpfGrid{Margin=new Thickness(0,0,0,10)};
            summary.ColumnDefinitions.Add(new ColumnDefinition());
            summary.ColumnDefinitions.Add(new ColumnDefinition());
            TextBlock ValueText(string value)=>new TextBlock{Text=value,FontSize=16,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(14,8,14,8),TextWrapping=TextWrapping.Wrap,ToolTip=value};
            var count=Section("Листы для экспорта",LayersShape,ValueText("Выбрано листов: "+selected.Count));
            var printer=Section("Выбранный принтер",PrinterShape,ValueText(pdf?(_printerCombo.SelectedItem as string??"Не выбран"):"PDF отключён"));
            count.Margin=new Thickness(0,0,5,0);printer.Margin=new Thickness(5,0,0,0);
            WpfGrid.SetColumn(printer,1);summary.Children.Add(count);summary.Children.Add(printer);
            header.Children.Add(summary);
            var paths=new StackPanel{Margin=new Thickness(13,7,13,2)};
            var pdfFolder=pdf?AddFolderPicker(paths,_updateModeCheck.IsChecked==true?"Папка выбора готового PDF":"Папка экспорта PDF",_folderBox.Text):null;
            var cadFolder=editable?AddFolderPicker(paths,"Папка редактируемых форматов",_editableFolderBox.Text):null;
            var pathCard=Section("Папки экспорта",FolderShape,paths);
            pathCard.Margin=new Thickness(0,0,0,10);header.Children.Add(pathCard);
            var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
            DockPanel.SetDock(footer,Dock.Bottom);panel.Children.Add(footer);
            var cancel=CreateButton("Отмена",false);Decorate(cancel,"M3,3 L17,17 M17,3 L3,17");cancel.IsCancel=true;footer.Children.Add(cancel);
            int action=0;
            if(pdf){
                var print=CreateButton("Печать PDF на принтер",false);Decorate(print,PrinterShape);print.Margin=new Thickness(8,0,0,0);footer.Children.Add(print);
                print.Click+=delegate{action=2;dialog.DialogResult=true;};
            }
            var export=CreateButton("Экспортировать",true);export.IsDefault=true;export.Margin=new Thickness(8,0,0,0);footer.Children.Add(export);
            export.Click+=delegate{
                if((pdfFolder!=null&&string.IsNullOrWhiteSpace(pdfFolder.Text))||(cadFolder!=null&&string.IsNullOrWhiteSpace(cadFolder.Text))){MessageBox.Show(dialog,"Укажи папку экспорта для выбранных форматов.");return;}
                action=1;dialog.DialogResult=true;
            };
            var list=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,CanUserSortColumns=false,
                ItemsSource=selected.Select(x=>new {x.Tom,x.Number,x.Name,Formats=format}).ToList(),HeadersVisibility=DataGridHeadersVisibility.Column,
                GridLinesVisibility=DataGridGridLinesVisibility.None,RowBackground=Brushes.White,AlternatingRowBackground=BrushFromHex("#F3F6FC"),AlternationCount=2,MinRowHeight=30};
            list.Columns.Add(new DataGridTextColumn{Header="Том",Binding=new WpfBinding("Tom"),ElementStyle=SheetTextStyle(false),Width=90});
            list.Columns.Add(new DataGridTextColumn{Header="Номер",Binding=new WpfBinding("Number"),ElementStyle=SheetTextStyle(true),Width=75});
            list.Columns.Add(new DataGridTextColumn{Header="Имя листа",Binding=new WpfBinding("Name"),ElementStyle=SheetTextStyle(false),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
            list.Columns.Add(new DataGridTextColumn{Header="Форматы",Binding=new WpfBinding("Formats"),ElementStyle=SheetTextStyle(true),Width=150});
            list.Margin=new Thickness(10,8,10,9);
            list.ColumnHeaderHeight=34;list.RowHeaderWidth=0;
            list.BorderBrush=BrushFromHex("#CCD8EA");
            panel.Children.Add(Section("Листы для экспорта",LayersShape,list));
            if(dialog.ShowDialog()!=true)return 0;
            if(action==1){
                if(pdfFolder!=null){_folderBox.Text=pdfFolder.Text.Trim();PrintPdfStore.RememberFolder(_folderBox.Text);}
                if(cadFolder!=null)_editableFolderBox.Text=cadFolder.Text.Trim();
                SavePreferences();
            }
            return action;
        }

        private void RaiseExternalEvent()
        {
            try
            {
                ExternalEventRequest request = _externalEvent.Raise();
                if(_busy)PrintPdfStore.Log("WINDOW EVENT RAISE "+request);
                if (request == ExternalEventRequest.Denied || request == ExternalEventRequest.TimedOut)
                    throw new InvalidOperationException("Revit не принял запрос. Закрой другие диалоги Revit и повтори.");
            }
            catch (Exception ex)
            {
                _handler.AbortOutput(ex.Message);
                SetBusy(false, "Не удалось передать запрос в Revit: " + ex.Message);
            }
        }

        private void OnExternalEventCompleted(PrintOperationResult result)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if(_closed)return;
                SetBusy(false, result == null ? "Revit не вернул результат." : result.Message);
                if(result!=null&&!result.IsPreview){
                    // Clear only printed sheets after submission; failed/unprocessed sheets remain marked.
                    if(_lastOutputMode==2){
                        var done=new HashSet<ElementId>(result.PrintedIds??new List<ElementId>());
                        foreach(var sheet in _sheets.Where(x=>done.Contains(x.Id)))sheet.IsSelected=false;
                    }else if(result.Success&&!result.Cancelled&&!_selectionEdited){
                        foreach(var sheet in SelectedForOutput())sheet.IsSelected=false;
                    }
                    RefreshBands(false);
                    _rangeAnchor=null;
                    _sheetGrid.SelectedItem=null;
                }
                if(result?.StoppedWithoutError==true){RequestPreview(false);return;}
                if (result == null || !result.Success)
                {
                    MessageBox.Show(this, result == null ? "Неизвестная ошибка операции." : result.Message, "MaxTools — печать", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (!result.IsPreview && !result.Cancelled)
                {
                    MessageBox.Show(this, result.Message, "MaxTools — готово", MessageBoxButton.OK, MessageBoxImage.Information);
                    if (_lastOutputMode == 0 || _lastOutputMode == 1) PrintPdfStore.RememberFolder(_folderBox.Text);
                    // Do not steal focus by opening Explorer automatically.
                }
                RequestPreview(false);
            }), DispatcherPriority.Normal);
        }

        internal void ShutdownPrint(){_handler.CancelRemaining();_batchTimer.Stop();_busy=false;DetachEvents();Close();}

        private void SetBusy(bool busy, string message)
        {
            _busy = busy;
            if(busy)_selectionEdited=false;
            WaitingControls(false);
            PrintPdfStore.Log("WINDOW BUSY="+busy+" "+message?.Replace("\n"," | "));
            if(busy){StopPreview();SavePreferences();_progress.Value=0;_batchTimer.Start();}
            else{_batchTimer.Stop();_progress.Value=0;}
            _progress.Visibility=busy?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
            _sheetGrid.IsEnabled = !busy;
            _setPanel.IsEnabled = !busy;
            _tomFilter.IsEnabled = !busy;
            _folderBox.IsEnabled = !busy;_selectButtons.IsEnabled=!busy;_previewCheck.IsEnabled=!busy;_browseButton.IsEnabled=!busy;
            _editableFolderBox.IsEnabled=!busy;_editableBrowseButton.IsEnabled=!busy;
            UpdateModeControls();
            _status.Text = message;
        }
    }
}
