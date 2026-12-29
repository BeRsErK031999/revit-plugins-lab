using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.UI.Vertical
{
    public sealed partial class VerticalWindow
    {
        const string Filter = "Параметры TrueBIM · КР (*.xml)|*.xml";
        public bool SaveOnly { get; private set; }
        string Kind { get { return cage ? "cage" : "wall"; } }

        StackPanel ProfileButtons()
        {
            var box = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center };
            var load = new Button { Content = "Открыть схему", ToolTip = "Загрузить настройки из XML" };
            var save = new Button { Content = "Сохранить схему", Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Сохранить текущие настройки для других элементов" };
            load.Click += delegate
            {
                try
                {
                    var dialog = new OpenFileDialog { Filter = Filter, CheckFileExists = true };
                    if (dialog.ShowDialog(this) == true) LoadProfile(dialog.FileName);
                }
                catch (Exception ex) { ProfileError(ex); }
            };
            save.Click += delegate
            {
                try
                {
                    if (Current == null) throw new InvalidOperationException("Сначала исправьте параметры и дождитесь предпросмотра.");
                    var dialog = new SaveFileDialog { Filter = Filter, DefaultExt = ".xml",
                        FileName = cage ? "Каркас.xml" : "Стена.xml", OverwritePrompt = true };
                    if (dialog.ShowDialog(this) == true) SaveProfile(dialog.FileName);
                }
                catch (Exception ex) { ProfileError(ex); }
            };
            box.Children.Add(load);
            box.Children.Add(save);
            return box;
        }

        void ProfileError(Exception ex)
        {
            MessageBox.Show(this, ex.Message, "TrueBIM · КР · Схема", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        XElement Steel(string role, int index)
        {
            var type = barTypes[index];
            return new XElement(role, new XAttribute("name", type.Name),
                new XAttribute("diameter", type.Diameter), new XAttribute("bend", type.BendDiameter),
                new XAttribute("nominal", type.NominalDiameter));
        }

        public string ProfileXml() { return Profile().ToString(SaveOptions.DisableFormatting); }

        XElement Profile()
        {
            var root = new XElement("Vertical", new XAttribute("version", 1), new XAttribute("kind", Kind),
                new XAttribute("border", border.IsChecked == true), new XAttribute("extra", extra.IsChecked == true),
                new XAttribute("pins", pins.IsChecked == true), new XAttribute("paired", cage && ties.SelectedIndex == 1),
                Steel("Main", main.SelectedIndex), Steel("Cross", cross.SelectedIndex));
            foreach (var kv in inputs)
                if (SaveField(kv.Key) && !WallKeys.Contains(kv.Key)) root.Add(new XElement("Field", new XAttribute("key", kv.Key), new XAttribute("text", kv.Value.Text)));
            foreach (var release in releases)
            {
                var element = new XElement("Release", new XAttribute("axis", release.Key), new XAttribute("value", release.Value));
                ReleaseTurn individual;
                if (bend.IsChecked == true && releaseTurns.TryGetValue(release.Key, out individual))
                    element.SetAttributeValue("turn", individual);
                root.Add(element);
            }
            SaveZones(root);
            SaveBends(root);
            SaveCage(root);
            SaveWall(root);
            SaveTieHook(root);
            return root;
        }

        void SaveProfile(string file)
        {
            XElement root = Profile();
            string temp = Path.Combine(Path.GetDirectoryName(file), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    new XDocument(root).Save(stream);
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        int SteelIndex(XElement element)
        {
            RequireProfile(element != null);
            string name = (string)element.Attribute("name");
            double d = (double)element.Attribute("diameter"), bend = (double)element.Attribute("bend");
            double nominal = (double?)element.Attribute("nominal") ?? d;
            var indices = Enumerable.Range(0, barTypes.Count).Where(i => barTypes[i].Name == name &&
                Math.Abs(barTypes[i].NominalDiameter - nominal) < 0.0001 &&
                Math.Abs(barTypes[i].Diameter - d) < 0.0001 && Math.Abs(barTypes[i].BendDiameter - bend) < 0.0001).ToArray();
            if (indices.Length != 1)
                throw new InvalidOperationException("Тип «" + name + "» отсутствует или неоднозначен. Проверьте проект.");
            return indices[0];
        }

        static void RequireProfile(bool ok)
        {
            if (!ok) throw new InvalidDataException("Проверьте версию и состав схемы. Схемы стен и каркасов загружаются отдельно.");
        }

        void LoadProfile(string file)
        {
            using (var stream = File.OpenRead(file)) Import(stream);
        }

        public void ImportProfile(string xml)
        {
            using (var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml))) Import(stream);
        }

        void Import(Stream input)
        {
            XElement root;
            var options = new XmlReaderSettings { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 300000 };
            using (var reader = XmlReader.Create(input, options)) root = XElement.Load(reader);
            string requestedHook = ReadTieHook(root);
            var applyCage = ReadCage(root);
            var applyWall = ReadWall(root);
            RequireProfile(root.Name == "Vertical" && ((string)root.Attribute("version") == "1" ||
                (string)root.Attribute("version") == "2" || (string)root.Attribute("version") == "3") &&
                (string)root.Attribute("kind") == Kind);
            int i = SteelIndex(root.Element("Main")), j = SteelIndex(root.Element("Cross"));
            bool frame = (bool)root.Attribute("border"), zone = (bool)root.Attribute("extra"),
                links = (bool)root.Attribute("pins"), paired = (bool)root.Attribute("paired");
            var fields = root.Elements("Field").ToDictionary(e => (string)e.Attribute("key"), e => (string)e.Attribute("text"));
            var custom = root.Elements("Release").ToDictionary(e => (string)e.Attribute("axis"), e => (double)e.Attribute("value"));
            RequireProfile(custom.Count <= 3000 && fields.All(p => p.Value != null && p.Value.Length <= 12) &&
                fields.Keys.All(k => inputs.ContainsKey(k) || (k == "tail" && !frame)) &&
                inputs.Keys.All(k => fields.ContainsKey(k) || (k == "tail" && !frame) || BendKeys.Contains(k) || JointKeys.Contains(k) ||
                    k == "axisOffset" || k == "axisRise" || k == "minimumGap" || WallKeys.Contains(k)) &&
                (!frame || inputs.ContainsKey("tail")) && (!cage || (!zone && !frame)) && (cage || !paired));
            var imported = ParseZones(root, fields);
            ReleaseTurn turn;
            bool atStart, atEnd;
            CheckBends(root, fields, out turn, out atStart, out atEnd);
            var overrides = new System.Collections.Generic.Dictionary<string, ReleaseTurn>();
            foreach (var item in root.Elements("Release").Where(r => r.Attribute("turn") != null))
            {
                ReleaseTurn individual;
                RequireProfile(Enum.TryParse((string)item.Attribute("turn"), out individual) &&
                    Enum.IsDefined(typeof(ReleaseTurn), individual) && turn != ReleaseTurn.Straight);
                overrides.Add((string)item.Attribute("axis"), individual);
            }
            foreach (var kv in fields)
                if (inputs.ContainsKey(kv.Key)) inputs[kv.Key].Text = kv.Value;
            main.SelectedIndex = i;
            cross.SelectedIndex = j;
            border.IsChecked = frame;
            extra.IsChecked = zone;
            pins.IsChecked = links;
            loadingBend = true;
            try { bend.IsChecked = turn != ReleaseTurn.Straight; }
            finally { loadingBend = false; }
            straightValue = bentValue = null;
            applyCage();
            applyWall();
            turnInput.SelectedIndex = Math.Max(0, (int)turn - 1);
            start.IsChecked = atStart;
            end.IsChecked = atEnd;
            if (cage)
            {
                ties.SelectedIndex = paired ? 1 : 0;
                if (tieHook.Items.Count > 0) tieHook.SelectedValue = requestedHook;
            }
            else
            {
                drafts.Clear();
                drafts.AddRange(imported);
                DisplayZone(0);
            }
            releases.Clear();
            releaseTurns.Clear();
            foreach (var item in overrides) releaseTurns.Add(item.Key, item.Value);
            foreach (var item in custom) releases.Add(item.Key, item.Value);
            Queue();
        }
    }
}
