using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace TrueBIM.Structures.UI
{
    // One drawing and one hit target per marker. Popup timing, positioning
    // and switching between markers belong to WPF's ToolTipService.
    public sealed class HelpMark : FrameworkElement
    {
        static readonly Drawing Normal = Glyph(Color.FromRgb(84, 105, 134), Colors.White);
        static readonly Drawing Highlight = Glyph(Colors.White, Color.FromRgb(30, 69, 148));
        string title, explanation;

        public HelpMark()
        {
            Width = Height = 20;
            VerticalAlignment = VerticalAlignment.Center;
            Cursor = Cursors.Help;
            ToolTipService.SetInitialShowDelay(this, 220);
            ToolTipService.SetBetweenShowDelay(this, 400);
            ToolTipService.SetShowDuration(this, 30000);
            ToolTipService.SetShowOnDisabled(this, true);
            ToolTipService.SetPlacement(this, PlacementMode.Top);
            ToolTipService.SetVerticalOffset(this, -4);
        }

        public HelpMark(string title, string text) : this()
        {
            Title = title;
            Text = text;
        }

        public string Title
        {
            get { return title; }
            set
            {
                title = value;
                AutomationProperties.SetName(this, "Подсказка. " + value);
                var tip = ToolTip as ToolTip;
                if (tip != null) tip.Tag = value;
            }
        }

        public string Text
        {
            get { return explanation; }
            set
            {
                explanation = value;
                Describe(this, value);
                // A string is sufficient for the service until the first hover.
                var tip = ToolTip as ToolTip;
                if (tip == null) ToolTip = value;
                else tip.Content = value;
            }
        }

        public static void Describe(DependencyObject target, string text)
        {
            AutomationProperties.SetHelpText(target, text ?? "");
        }

        protected override AutomationPeer OnCreateAutomationPeer()
        {
            return new FrameworkElementAutomationPeer(this);
        }

        protected override void OnToolTipOpening(ToolTipEventArgs e)
        {
            // The card is allocated only for a marker that is actually used.
            if (!(ToolTip is ToolTip))
            {
                var style = TryFindResource("FieldHelpTip") as Style;
                if (style != null)
                    ToolTip = new ToolTip { Style = style, Tag = title, Content = explanation };
            }
            base.OnToolTipOpening(e);
        }

        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            dc.DrawDrawing(IsMouseOver ? Highlight : Normal);
        }

        static Drawing Glyph(Color color, Color background)
        {
            var foreground = new SolidColorBrush(color);
            var fill = new SolidColorBrush(background);
            var figure = new DrawingGroup();
            using (var dc = figure.Open())
            {
                dc.DrawEllipse(fill, new Pen(background == Colors.White ? foreground : fill, 1.1),
                    new Point(10, 10), 7.15, 7.15);
                var pen = new Pen(foreground, 1.45) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawGeometry(null, pen, Geometry.Parse("M7.96,8.05 C8.05,5.55 12.02,5.47 12.08,7.88 C12.1,9.76 10,9.55 10,11.38"));
                dc.DrawEllipse(foreground, null, new Point(10, 13.95), .88, .88);
            }
            figure.Freeze();
            return figure;
        }

        public static FrameworkElement Beside(FrameworkElement caption, string title, string text)
        {
            var row = new Grid();
            ArrangeLabel(row, caption, new HelpMark(title, text));
            return row;
        }

        internal static void ArrangeLabel(Grid row, FrameworkElement caption, HelpMark mark)
        {
            row.HorizontalAlignment = HorizontalAlignment.Left;
            row.VerticalAlignment = VerticalAlignment.Center;
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(mark, 1);
            row.Children.Add(caption);
            row.Children.Add(mark);
        }
    }

    // The marker owns its column, so a long caption wraps instead of
    // obscuring the field, its unit or the clickable part of another row.
    public sealed class HelpLabel : Grid
    {
        readonly TextBlock caption = new TextBlock { TextWrapping = TextWrapping.Wrap };
        readonly HelpMark mark = new HelpMark();
        string title;

        public HelpLabel()
        {
            caption.SetResourceReference(TextBlock.StyleProperty, "Caption");
            HelpMark.ArrangeLabel(this, caption, mark);
        }

        public string Text
        {
            get { return caption.Text; }
            set { caption.Text = value; mark.Title = title ?? value; }
        }

        public string Title
        {
            get { return title ?? Text; }
            set { title = value; mark.Title = value ?? Text; }
        }

        public string Help
        {
            get { return mark.Text; }
            set { mark.Text = value; }
        }
    }
}
