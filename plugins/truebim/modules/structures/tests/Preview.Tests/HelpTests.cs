using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TrueBIM.Structures.UI;

internal static class HelpTests
{
    static IEnumerable<FrameworkElement> Children(DependencyObject parent)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            var element=child as FrameworkElement;
            if(element!=null)yield return element;
            foreach(var nested in Children(child))yield return nested;
        }
    }

    static Rect Bounds(FrameworkElement child,Visual root)
    {
        return child.TransformToAncestor(root).TransformBounds(new Rect(child.RenderSize));
    }

    static Rect VisibleBounds(FrameworkElement child,Visual root)
    {
        var rect=Bounds(child,root);
        // A scrolled-out row may have the same coordinates as the fixed footer.
        // Only the part inside the scroll viewport participates in hit testing.
        for(var p=VisualTreeHelper.GetParent(child);p!=null && p!=root;p=VisualTreeHelper.GetParent(p))
        {
            var viewport=p as ScrollContentPresenter;
            if(viewport!=null)rect.Intersect(Bounds(viewport,root));
        }
        return rect;
    }

    static void Check(bool ok,string message)
    {
        if(!ok)throw new Exception("Field help: "+message);
    }

    // ToolTipEventArgs has no public constructor in WPF. Raise the same
    // opening event without moving the user's mouse during offscreen tests.
    static ToolTip Open(HelpMark mark)
    {
        var args=(ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
            BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{true},null);
        mark.RaiseEvent(args);
        var tip=mark.ToolTip as ToolTip;
        Check(tip!=null && !tip.Focusable && !tip.IsHitTestVisible,mark.Title+" not available");
        tip.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        tip.Arrange(new Rect(tip.DesiredSize));
        var lines=Children(tip).OfType<TextBlock>().Select(t=>t.Text);
        Check(lines.SequenceEqual(new[]{mark.Title,mark.Text}) && tip.ActualWidth<=304 && tip.ActualHeight>30,
            mark.Title+" blank, stale or oversized popup");
        return tip;
    }

    public static void CheckFirstUse(Window window)
    {
        window.UpdateLayout();
        var marks=Children(window).OfType<HelpMark>().Where(m=>m.IsVisible).ToArray();
        Check(marks.Length>0 && marks.All(m=>m.ToolTip is string),"Popups created before hover");
        Open(marks[0]);
        Check(marks.Skip(1).All(m=>m.ToolTip is string),"Opening one marker initialized other cards");
    }

    public static HelpMark Inspect(Window window,int minimum,string title=null)
    {
        window.UpdateLayout();
        var root=(FrameworkElement)window.Content;
        var controls=Children(root).Where(c=>c.IsVisible).ToArray();
        var marks=controls.OfType<HelpMark>().ToArray();
        Check(marks.Length>=minimum,window.Title+" missing help ("+marks.Length+")");
        var fields=controls.Where(c=>c is TextBox || c is ComboBox || c is Slider ||
            c is CheckBox || c is Button || c is HelpMark).ToArray();
        var layout=fields.Select(f=>Bounds(f,root)).ToArray();
        var visible=fields.Select(f=>VisibleBounds(f,root)).ToArray();
        var focus=Keyboard.FocusedElement;
        foreach(var mark in marks)
        {
            var box=Bounds(mark,root);
            Check(box.Width>=19 && box.Height>=19 && box.Left>=-1 && box.Right<=root.ActualWidth+1,
                mark.Title+" clipped "+box);
            Check(!mark.Focusable && ToolTipService.GetInitialShowDelay(mark)<=300 &&
                !string.IsNullOrWhiteSpace(mark.Title) && !string.IsNullOrWhiteSpace(mark.Text) &&
                AutomationProperties.GetHelpText(mark)==mark.Text,mark.Title+" missing text or slow hover");
            var hit=VisibleBounds(mark,root);
            for(int i=0;i<fields.Length;i++)
            {
                if(mark==fields[i])continue;
                var intersection=Rect.Intersect(hit,visible[i]);
                Check(intersection.Width<=.5 || intersection.Height<=.5,
                    mark.Title+" overlaps "+fields[i].GetType().Name+" "+fields[i].Name);
            }
            var tip=Open(mark);
            Check(ReferenceEquals(tip,Open(mark)),mark.Title+" reallocated on second opening");
        }
        window.UpdateLayout();
        Check(focus==Keyboard.FocusedElement && layout.SequenceEqual(fields.Select(f=>Bounds(f,root))),
            "Opening help shifted fields or focus");
        return title==null?marks[0]:marks.First(m=>m.Title==title);
    }

    public static void CheckChanged(HelpMark mark,string title)
    {
        Check(mark.Title==title && mark.IsVisible,"Incorrect frame mode");
        Open(mark);
    }
}
