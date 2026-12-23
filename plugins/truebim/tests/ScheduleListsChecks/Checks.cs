using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TrueBIM.App.Modules.ScheduleLists
{
    internal static class Checks
    {
        private class Sample : ITable
        {
            public string Title { get { return "Ведомость отделки помещений"; } }
            public string Grouping { get { return "Группировка · Тип отделки пола"; } }
            public Choice[] Sources { get; set; }
            public Choice[] Targets { get; set; }
            public int[][] Groups { get { return new[] { new[] {0,1,2,3,4,5}, new[] {6,7}, new[] {8}, new[] {9,10} }; } }
            public int Reads;
            public Value[] ReadSource(Choice source)
            {
                ++Reads;
                return Words("1|2|3|4|6|9|7|8|5|10|11");
            }
            public string[] ReadTarget(Choice target)
            {
                return Enumerable.Repeat("1, 2, 3, 4, 6",6).Concat(new[] {"","","5","10","11"}).ToArray();
            }
        }
        private static int count;
        private static Value[] Words(string s) { return s.Split('|').Select(x => new Value(x)).ToArray(); }
        private static void Equal(object expected, object actual)
        {
            if (!Object.Equals(expected, actual)) throw new Exception("Expected [" + expected + "] got [" + actual + "]");
            ++count;
        }

        private static void Check(string input, string expected, int separator = 0, int range = 1)
        {
            Equal(expected, ListFormat.Join(Words(input), separator, range));
        }

        private static void Idle(Window window)
        {
            window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(delegate {}));
        }

        private static void Press(TextBox input, Key key)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(input),0,key);
            args.RoutedEvent = Keyboard.PreviewKeyDownEvent;
            input.RaiseEvent(args);
            if (!args.Handled)
            {
                args.RoutedEvent=Keyboard.KeyDownEvent;
                input.RaiseEvent(args);
            }
        }

        private static void CheckSearch(ListWindow window, Choice src, Choice dst, Choice combined)
        {
            var source = window.SourceBox;
            var target = window.TargetBox;
            var input = (TextBox)source.Template.FindName("PART_EditableTextBox",source);
            var output = (TextBox)target.Template.FindName("PART_EditableTextBox",target);
            Equal(true,source.IsEditable);
            Equal(true,target.IsEditable);
            Equal(false,window.SeparatorBox.IsEditable);
            Equal(false,window.RangeBox.IsEditable);
            source.IsDropDownOpen=true;
            Idle(window);
            Equal(src.Label,input.Text);
            input.Text="оМе";
            Idle(window);
            Equal("оМе",input.Text);
            Equal(2,source.Items.Count);
            Equal(src,source.Items[0]);
            Equal(dst,source.Items[1]);
            Equal(false,window.ApplyButton.IsEnabled);
            Equal(dst,window.Target);
            Equal("1..4, 6, 9",window.Rows[0].After);
            input.Text="системный";
            Equal(0,source.Items.Count);
            Press(input,Key.Enter);
            Equal(true,source.IsDropDownOpen);
            Press(input,Key.Escape);
            Idle(window);
            Equal(src,source.SelectedItem);
            Equal(src.Label,input.Text);
            Equal(false,source.Searching);
            Equal(4,source.Items.Count);
            Equal(true,window.ApplyButton.IsEnabled);
            source.IsDropDownOpen=true;
            Idle(window);
            Equal(src.Label,input.SelectedText);
            input.SelectedText="н";
            Idle(window);
            Equal("н",input.Text);
            input.Select(input.Text.Length,0);
            input.SelectedText="Ом";
            Idle(window);
            Equal("нОм",input.Text);
            Equal(2,source.Items.Count);
            Press(input,Key.Down);
            Idle(window);
            Equal("нОм",input.Text);
            Press(input,Key.Down);
            Idle(window);
            Equal("нОм",input.Text);
            Press(input,Key.Enter);
            Idle(window);
            Equal(dst,source.SelectedItem);
            Equal(false,window.ApplyButton.IsEnabled);
            source.SelectedItem=src;
            source.IsDropDownOpen=true;
            input.Text="Код";
            Equal(0,source.Items.Count);
            input.Text="";
            Equal(4,source.Items.Count);
            input.Text="ПИСАН";
            Equal(1,source.Items.Count);
            Press(input,Key.Enter);
            Idle(window);
            Equal(combined,source.SelectedItem);
            Equal(combined.Label,input.Text);
            Equal(4,source.Items.Count);
            Equal(true,window.ApplyButton.IsEnabled);
            window.ScheduleOnly.IsChecked=false;
            target.IsDropDownOpen=true;
            output.Text="оД";
            Equal(1,target.Items.Count);
            Equal("Код",target.Items[0].ToString());
            target.IsDropDownOpen=false;
            Idle(window);
            Equal(dst,window.Target);
            Equal(dst.Label,output.Text);
            target.IsDropDownOpen=true;
            output.Text="код";
            Idle(window);
            var row = (ComboBoxItem)target.ItemContainerGenerator.ContainerFromIndex(0);
            row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left)
                { RoutedEvent=Mouse.MouseUpEvent });
            Idle(window);
            Equal("Код",window.Target.Label);
            Equal(false,target.Searching);
            Equal(2,target.Items.Count);
            target.IsDropDownOpen=true;
            output.Text="обЩий";
            Equal(0,target.Items.Count);
            output.Text="ереч";
            Equal(1,target.Items.Count);
            Press(output,Key.Enter);
            Idle(window);
            Equal(dst,window.Target);
            Equal(dst.Label,output.Text);
            target.SelectedItem=dst;
            source.SelectedItem=src;
            window.ScheduleOnly.IsChecked=true;
            Idle(window);
        }

        private static void PanelGrouping()
        {
            Equal(true, GroupingRules.OnType(false,true,true,true));
            Equal(false, GroupingRules.OnType(false,false,true,true));
            Equal(true, GroupingRules.OnType(false,null,false,true));
            Equal(true, GroupingRules.OnType(false,false,false,true));
            Equal(false, GroupingRules.OnType(false,true,true,false));
            Equal(false, GroupingRules.OnType(false,null,true,false));
            Equal(null, GroupingRules.OnType(false,null,true,true));
            Equal(true, GroupingRules.OnType(true,null,false,false));
            // Same height with two widths and a repeated width at another height.
            var marks = Words("2-1-1-87|2-1-1-86|2-1-1-27|2-1-1-25|2-1-1-56|2-1-1-33|2-1-1-19");
            object[] h = {1025d,1130d,3600d,3600d,3600d,4750d,3600d};
            object[] l = {160d,330d,425d,425d,425d,425d,475d};
            var groups = GroupingRules.Split(new[]{Enumerable.Range(0,marks.Length).ToArray()},h,false,x=>x.ToString());
            groups = GroupingRules.Split(groups,l,false,x=>x.ToString());
            Equal(5,groups.Count);
            var current = Enumerable.Repeat("2-1-1-1..2-1-1-87",marks.Length).ToArray();
            var rows = groups.Select(g=>new PreviewRow(g,marks,current,0,1)).ToArray();
            Equal("2-1-1-87",rows[0].After);
            Equal("2-1-1-25, 2-1-1-27, 2-1-1-56",rows[2].After);
            Equal("2-1-1-19",rows[3].After);
            Equal("2-1-1-33",rows[4].After);
            Equal(7,rows.SelectMany(r=>r.Changes).Distinct().Count());
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                PanelGrouping();
                Check("1|2|3|4|6|9|3","1..4, 6, 9");
                Check("2|1","1, 2");
                Check("2|1|3","1-3",0,2);
                Check("1|2|3|4","1, 2, 3, 4",0,0);
                Check("10|2|3|11","2; 3; 10; 11",1);
                Check("3|1|2|6","1..3 / 6",2);
                Check("2|3|5|4|8","2..5\r\n8",3);
                Check(" | x|x |x|","x");
                Check(" || ","");
                Check("М1-2-2|М1-2-3|М1-2-1|М1-3-4","М1-2-1..М1-2-3, М1-3-4");
                Check("М1-2-1|М1-2-2|М1-3-3","М1-2-1, М1-2-2, М1-3-3");
                Check("1.03|1.01|1.02","1.01..1.03");
                Check("003|001|002","001..003");
                Check("007|008|9","007, 008, 9");
                Check("А11|А10|А9|Б1","А9..А11, Б1");
                Check("3|5|1|2|7|6","1..3, 5..7");
                Check("1а|2а|3а","1а, 2а, 3а");
                Check("A2|A1|A3|A3","A1..A3");
                Equal("120, 125, 130", ListFormat.Join(new[] { new Value("130",1301), new Value("120",1201),
                    new Value("125",1252),new Value("120",1203)},0,1));
                Equal("1,1; 1,2; 1,3",ListFormat.Join(new[] {new Value("1,3",1.3),new Value("1,1",1.1),new Value("1,2",1.2)},1,1));
                Equal("1 см..3 см",ListFormat.Join(new[] {new Value("1 см",1),new Value("2 см",2),new Value("3 см",3)},0,1));
                Equal("1..10000",ListFormat.Join(Enumerable.Range(1,10000).Reverse().Select(x=>new Value(x.ToString())),0,1));
                var empty = new PreviewRow(new[] {0,1}, Words(" |"), new[] {"Старое","Старое"},0,0);
                Equal(false,empty.Changed); Equal(true,empty.Empty);
                var mixed = new PreviewRow(new[] {0,1},Words("1|1"),new[] {"1","2"},0,0);
                Equal("‹Разные значения›",mixed.Before); Equal(1,mixed.Changes.Single()); Equal(true,mixed.Overwrites);
                var sample = new Sample();
                var match = new RowMatch(4);
                var split = new[] { new[] { 0,1 },new[] { 2,3 }};
                var cells = Words("30|40|10|20");
                Equal(false,match.Refine(new[]{"A","B","C","D"},new[]{"C","C","A","B"}));
                Equal(true,match.Refine(new[]{"x","x","y","y"},new[]{"y","y","x","x"}));
                Equal("10",match.Resolve(cells,split)[0].Text);
                bool refused = false;
                try { match.Resolve(cells,null); } catch (InvalidOperationException) { refused=true; }
                Equal(true,refused);
                Equal(true,match.Refine(new[]{"A","B","C","D"},new[]{"D","C","B","A"}));
                Equal(true,match.Unique);
                Equal("20",match.Resolve(cells,null)[0].Text);
                Equal("30",match.Resolve(cells,null)[3].Text);
                Equal("Номер листа · экземпляр · системный",Choice.Describe("Номер листа",false,true,false,false));
                Equal("Том · экземпляр · пользовательский проектный",Choice.Describe("Том",false,false,true,false));
                Equal("История · тип · общий проектный",Choice.Describe("История",true,false,true,true));
                Equal("Ширина · тип · семейства",Choice.Describe("Ширина",true,false,false,false));
                Equal("Код · экземпляр · общий семейства",Choice.Describe("Код",false,false,false,true));
                var src = new Choice {Key="s", Name="Номер", Label=Choice.Describe("Номер",false,true,false,false)};
                var dst = new Choice {Key="t", Name="Перечень номеров", Label=Choice.Describe("Перечень номеров",false,false,true,true)};
                var extra = new Choice {Key="extra", Label="Код"};
                var hidden = new Choice {Key="h", Label="Скрытый столбец", FieldOrder=0, OnlyInSchedule=true};
                var combined = new Choice {Key="c", Name="Описание", Label="Описание · объединённое поле", FieldOrder=2};
                src.FieldOrder=1; dst.FieldOrder=3;
                sample.Sources = new[] {src,dst,extra,hidden,combined}; sample.Targets = new[] {dst,extra};
                string config = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".xml");
                try
                {
                    Equal(null, Preferences.Load(config).Target);
                    File.WriteAllText(config,"invalid");
                    Equal(0, Preferences.Load(config).Range);
                    new Preferences {Source="missing",Target="t",Separator=2,Range=1}.Save(config);
                    var last = Preferences.Load(config);
                    Equal(2,last.Separator); Equal(1,last.Range);
                    Equal(null,Preferences.Find(sample.Sources,last.Source));
                    Equal(null,Preferences.Find(new[]{src,src},"s"));
                    var window = new ListWindow(sample,last);
                    Equal(dst,window.Target); Equal(null,window.SourceBox.SelectedItem);
                    Equal(false,window.ApplyButton.IsEnabled);
                    window.SourceBox.SelectedItem=dst;
                    Equal(false,window.ApplyButton.IsEnabled);
                    window.SourceBox.SelectedItem=src;
                    Equal(true,window.ApplyButton.IsEnabled);
                    Equal("1..4 / 6 / 9",window.Rows[0].After);
                    window.SeparatorBox.SelectedIndex=0;
                    Equal(1,sample.Reads);
                    Equal("1..4, 6, 9",window.Rows[0].After);
                    Equal(10,window.Rows.Sum(x=>x.Changes.Length));
                    Equal(false,window.Rows[2].Changed);
                    window.Options.Save(config);
                    Equal("s",Preferences.Load(config).Source);
                    Equal(4,window.SourceBox.Items.Count);
                    Equal(false,window.SourceBox.Items.Contains(hidden));
                    window.SourceBox.SelectedItem=extra;
                    window.ScheduleOnly.IsChecked=true;
                    Equal(null,window.SourceBox.SelectedItem);
                    Equal(false,window.ApplyButton.IsEnabled);
                    Equal(dst,window.Target);
                    Equal(1,window.TargetBox.Items.Count);
                    Equal(hidden,window.SourceBox.Items[0]);
                    Equal(src,window.SourceBox.Items[1]);
                    Equal(combined,window.SourceBox.Items[2]);
                    window.SourceBox.SelectedItem=src;
                    window.Options.Save(config);
                    Equal(true,Preferences.Load(config).ScheduleOnly);
                    window.ScheduleOnly.IsChecked=false;
                    Equal(src,window.SourceBox.SelectedItem);
                    window.TargetBox.SelectedItem=extra;
                    window.ScheduleOnly.IsChecked=true;
                    Equal(null,window.Target);
                    Equal(null,window.Rows);
                    window.TargetBox.SelectedItem=dst;
                    var content = (FrameworkElement)window.Content;
                    window.WindowStartupLocation=WindowStartupLocation.Manual;
                    window.Left=-20000; window.Top=-20000;
                    window.ShowInTaskbar=false;
                    window.ShowActivated=false;
                    window.Show();
                    window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                        new Action(delegate {}));
                    content.UpdateLayout();
                    Equal("?",window.GuideButton.Content);
                    Equal("Открыть методичку (PDF)",window.GuideButton.ToolTip);
                    Equal(true,File.Exists(ListWindow.GuidePath));
                    CheckSearch(window,src,dst,combined);
                    window.Close();
                }
                finally { File.Delete(config); }
                Console.WriteLine("Passed {0} checks",count);
                return 0;
            }
            catch(Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
