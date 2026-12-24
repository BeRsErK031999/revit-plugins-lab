using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.UI.IsoFields
{
    public partial class IsoWindow
    {
        private IsoDxfSetup savedDxf;
        private Func<IsoDxfSetup,IsoDxfGeometry,CancellationToken,Task> prepareDxf;

        // Only the adapter for an editable plan supplies a write callback.
        // Explorer and audit windows can always inspect local files.
        public void EnableDxf(IsoDxfSetup saved, bool exists, string warning,
            Func<IsoDxfSetup,IsoDxfGeometry,CancellationToken,Task> prepare)
        {
            if (whole || survey != null) return;
            savedDxf = saved;
            prepareDxf = prepare;
            DxfTool.Content = exists ? "Настроить DXF…" : "Открыть DXF…";
            RemoveDxf.Visibility = exists && prepare != null ? Visibility.Visible : Visibility.Collapsed;
            DxfStatus.Visibility = Visibility.Visible;
            DxfStatus.Text = !string.IsNullOrEmpty(warning) ? warning :
                saved == null ? (exists ? "Файл не привязан на этом компьютере. Выберите DXF и проверьте точки." :
                "Для DXF на плане не требуется загружать ASP.") :
                Path.GetFileName(saved.Path) + " · " + saved.Opacity + " % · " +
                    (saved.AutoRefresh ? "автообновление на активном плане" : "обновление вручную");
        }

        private async void CompareDxf(object sender, RoutedEventArgs e)
        {
            if (!ready || !DxfTool.IsEnabled) return;
            try
            {
                var viewer = new IsoDxfView(Raster == null ? null : Map, whole ? null : slab) { Owner = this };
                if (prepareDxf != null) viewer.EnablePlacement(savedDxf);
                if (viewer.ShowDialog() != true || prepareDxf == null || viewer.Placement == null || !ready) return;
                var selection = viewer.Placement;
                if (RemoveDxf.Visibility == Visibility.Visible || selection.AutoRefresh)
                {
                    var note = RemoveDxf.Visibility == Visibility.Visible
                        ? "Заменить подложку DXF на этом плане?" : "Добавить DXF и включить автообновление?";
                    if (selection.AutoRefresh)
                        note += "\n\nTrueBIM будет обновлять изображение при изменении выбранного файла на активном плане. Путь сохраняется на этом компьютере.";
                    note += "\n\nЧисленное поле As и арматура останутся без изменений.";
                    if (MessageBox.Show(this, note, "TrueBIM · КР", MessageBoxButton.OKCancel,
                        MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                }
                saving = true;
                UpdateActions();
                Status("Готовлю прозрачную подложку DXF…");
                await prepareDxf(selection, viewer.Geometry, lifetime.Token);
                if (!ready) return;
                Action = IsoAction.Dxf;
                DialogResult = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (ready) Status(IsoInput.Explain(ex), true); }
            finally { saving = false; if (ready) UpdateActions(); }
        }

        private void DetachDxf(object sender, RoutedEventArgs e)
        {
            if (prepareDxf == null || !RemoveDxf.IsEnabled || RemoveDxf.Visibility != Visibility.Visible) return;
            Action = IsoAction.RemoveDxf;
            DialogResult = true;
        }
    }
}
