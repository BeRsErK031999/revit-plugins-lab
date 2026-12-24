using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using Autodesk.Revit.DB;
using ComboBox = System.Windows.Controls.ComboBox;

namespace MaxToolsPrint.Revit
{
    internal sealed partial class PrintWindow
    {
        private DockPanel _setPanel;
        private ComboBox _setNames;
        private string _setsPath;

        private DockPanel CreateSetPanel(Document document)
        {
            string key = document.ProjectInformation.UniqueId + "|" + document.PathName.ToUpperInvariant();
            using (var sha = SHA256.Create())
            {
                string hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "");
                _setsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MaxToolsPrint", "PrintSets", hash + ".xml");
            }

            _setPanel = new DockPanel();
            var save = CreateButton("Сохранить", false);
            var load = CreateButton("Загрузить", false);
            SetIcon(load,LoadShape,"Загрузить набор листов");
            SetIcon(save,SaveShape,"Сохранить набор листов");
            save.Click += delegate { UseSet(true); };
            load.Click += delegate { UseSet(false); };
            foreach (var button in new[] { save, load })
            {
                DockPanel.SetDock(button, Dock.Right);
                button.Margin = new Thickness(5, 0, 0, 0);
                _setPanel.Children.Add(button);
            }
            _setNames = CreateCombo();
            _setNames.MinWidth=60;
            _setNames.IsEditable = true;
            _setNames.IsTextSearchEnabled = false;
            _setNames.Margin = new Thickness(0);
            _setNames.ToolTip = "Введи имя нового набора или выбери сохранённый набор";
            _setPanel.Children.Add(_setNames);
            try { RefreshNames(ReadSets()); }
            catch (Exception ex) { MessageBox.Show("Не удалось прочитать наборы листов. " + ex.Message, "MaxToolsPrint"); }
            return _setPanel;
        }

        private XElement ReadSets()
        {
            return File.Exists(_setsPath) ? XElement.Load(_setsPath) : new XElement("Sets");
        }

        private void RefreshNames(XElement sets)
        {
            _setNames.ItemsSource = sets.Elements("Set").Select(x => (string)x.Attribute("name")).OrderBy(x => x).ToList();
        }

        private void UseSet(bool save)
        {
            try
            {
                string name = _setNames.Text.Trim();
                if (name.Length == 0) { _status.Text = "Укажи название набора."; return; }
                var sets = ReadSets();
                var existing = sets.Elements("Set").FirstOrDefault(x =>
                    string.Equals((string)x.Attribute("name"), name, StringComparison.OrdinalIgnoreCase));
                if (!save)
                {
                    if (existing == null) { _status.Text = "Выбери сохранённый набор."; return; }
                    var ids = new HashSet<string>(existing.Elements("Sheet").Select(x => x.Value));
                    foreach (var sheet in _sheets) sheet.IsSelected = ids.Remove(sheet.UniqueId);
                    UpdateSelectedCount();
                    if (ids.Count > 0) _status.Text += " Недоступно листов из набора: " + ids.Count + ".";
                    return;
                }

                var selected = SelectedForOutput();
                if (selected.Count == 0) { _status.Text = "Отметь листы для сохранения."; return; }
                if (existing != null && MessageBox.Show(this, "Заменить набор «" + name + "»?", "MaxToolsPrint",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                existing?.Remove();
                sets.Add(new XElement("Set", new XAttribute("name", name),
                    selected.Select(x => new XElement("Sheet", x.UniqueId))));
                Directory.CreateDirectory(Path.GetDirectoryName(_setsPath));
                string temp = _setsPath + "." + Guid.NewGuid() + ".tmp";
                try
                {
                    sets.Save(temp);
                    if (File.Exists(_setsPath)) File.Replace(temp, _setsPath, null);
                    else File.Move(temp, _setsPath);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                RefreshNames(sets);
                _setNames.Text = name;
                _status.Text = "Набор «" + name + "» сохранён. Листов: " + selected.Count + ".";
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "MaxTools — наборы листов"); }
        }
    }
}
