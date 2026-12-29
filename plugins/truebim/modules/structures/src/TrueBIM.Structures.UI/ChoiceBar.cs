using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace TrueBIM.Structures.UI
{
    // One small radio group. No collection view or dependency on the active item in Revit.
    public sealed class ChoiceBar : ContentControl
    {
        readonly RadioButton[] buttons;
        int selected=-1;
        public event Action Changed;
        public int SelectedIndex
        {
            get { return selected; }
            set
            {
                if(value==selected)return;
                if(value < -1 || value >= buttons.Length)throw new ArgumentOutOfRangeException("value");
                int old=selected;
                selected=value;
                if(value>=0)buttons[value].IsChecked=true;
                else if(old>=0)buttons[old].IsChecked=false;
                var handler=Changed;
                if(handler!=null)handler();
            }
        }
        public string SelectedValue
        {
            get { return selected<0?"":(string)buttons[selected].Content; }
            set
            {
                SelectedIndex=Array.FindIndex(buttons,b=>string.Equals((string)b.Content,value,StringComparison.Ordinal));
            }
        }

        internal ChoiceBar(string[] options,Style itemStyle,DataTemplate presentation)
        {
            Focusable=false;
            KeyboardNavigation.SetTabNavigation(this,KeyboardNavigationMode.Once);
            var row=new UniformGrid { Rows=1 };
            KeyboardNavigation.SetDirectionalNavigation(row,KeyboardNavigationMode.Cycle);
            buttons=new RadioButton[options.Length];
            for(int i=0;i<options.Length;i++)
            {
                int index=i;
                var item=new RadioButton { Content=options[i], ContentTemplate=presentation, Style=itemStyle };
                AutomationProperties.SetName(item,options[i]);
                item.Checked+=delegate { SelectedIndex=index; };
                buttons[i]=item;
                row.Children.Add(item);
            }
            Content=row;
        }
        internal void FocusOption() { buttons[Math.Max(0,selected)].Focus(); }
    }
}
