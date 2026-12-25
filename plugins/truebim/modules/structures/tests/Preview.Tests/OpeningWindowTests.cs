using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrueBIM.Structures.UI.OpeningReview;

internal static class OpeningWindowTests
{
    static void Check(bool success, string reason)
    {
        if (!success) throw new Exception("Openings UI: " + reason);
    }

    static T Find<T>(Window w, string id) where T : FrameworkElement
    {
        var item = w.FindName(id) as T;
        Check(item != null, id + " missing");
        return item;
    }

    static void Click(Window w, string id)
    {
        var button = Find<Button>(w,id);
        Check(button.IsEnabled, id + " disabled");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        w.UpdateLayout();
    }

    static OpeningContext Sample()
    {
        var context = new OpeningContext
        {
            Caption = "ID 2048   ·   Тестовая плита   ·   6 000 × 4 000 × 250 мм",
            Groups = 2, Holes = 3, Piers = 1, ConcreteB40 = true,
            Notice = "Направление «буквы» задано по кромке плиты.",
            Background = Enumerable.Range(0,4).Select(i => new List<LayerInput>
            {
                new LayerInput(12, i == 0 || i == 3 ? 50 : 35)
            }).ToArray(),
            PreviousFrameKey = "test"
        };
        context.FrameTypes.Add("test", "(Сборка) Каркас • 201п · Кп-1");
        context.FrameTypes.Add("long", new string('Я',170));
        context.Paths.Add(new ReviewPath(PathKind.Concrete,new double[] {0,0,6000,0,6000,4000,0,4000}));
        context.Paths.Add(new ReviewPath(PathKind.Hole,new double[] {1200,900,1750,900,1750,1800,1200,1800}));
        context.Paths.Add(new ReviewPath(PathKind.Hole,new double[] {1870,900,2420,900,2420,1800,1870,1800}));
        context.Paths.Add(new ReviewPath(PathKind.Pier,new double[] {1750,1350,1870,1350},"120 мм"));
        context.Paths.Add(new ReviewPath(PathKind.Hole,Enumerable.Range(0,64)
            .SelectMany(i => new[]{4200 + 500 * Math.Cos(i*Math.PI/32),2450 + 500 * Math.Sin(i*Math.PI/32)}).ToArray()));
        return context;
    }

    static OpeningPreview Result()
    {
        var p = new OpeningPreview
        {
            Summary = "Заменятся только ранее созданные детали обрамления.",
            CanApply = true, Replaced = 4, Straight = 32, Frames = 1
        };
        foreach (var group in new[] {new Rect(1200,900,1220,900),new Rect(3700,1950,1000,1000)})
        foreach (var layer in new[] { PathKind.Top, PathKind.Bottom })
        foreach (int d in new[] {50,150})
        {
            foreach (double x in new[] { group.Left-d, group.Right+d })
                p.Paths.Add(new ReviewPath(layer, new[] { x,group.Top-350,x,group.Bottom+350 }, "Ø10"));
            foreach (double y in new[] { group.Top-d, group.Bottom+d })
                p.Paths.Add(new ReviewPath(layer, new[] { group.Left-350,y,group.Right+350,y }, "Ø10"));
        }
        p.Paths.Add(new ReviewPath(PathKind.Frame,new double[]{1810,550,1810,2150}, "Кп-1 · 1 600 мм"));
        p.Warnings.Add("Проверьте длину каркаса в перешейке шириной 120 мм.");
        return p;
    }

    static void Render(Window w, string name)
    {
        var root = (FrameworkElement)w.Content;
        var image = new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        image.Render(root);
        var plan = Find<OpeningCanvas>(w,"Plan");
        var clip = plan.TransformToAncestor(root).TransformBounds(new Rect(plan.RenderSize));
        var bounds = new Int32Rect((int)clip.Left,(int)clip.Top,(int)clip.Width,(int)clip.Height);
        var pixels = new byte[bounds.Width*bounds.Height*4];
        image.CopyPixels(bounds,pixels,bounds.Width*4,0);
        int framePixels = 0;
        for (int i=0;i<pixels.Length;i+=4)
            if (pixels[i]==167 && pixels[i+1]==64 && pixels[i+2]==128) framePixels++;
        Check(framePixels>40,"no frame projection");
        var folder = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault() ?? "artifacts";
        Directory.CreateDirectory(folder);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(Path.Combine(folder,name))) encoder.Save(stream);
    }

    internal static void Run()
    {
        int calls = 0;
        OpeningInput input = null;
        var window = new OpeningWindow(Sample(), x =>
        {
            calls++;
            input = x;
            if (x.A == 99) throw new InvalidOperationException("Недостаточно места");
            var result = Result();
            if (x.A == 98) result.CanApply = false;
            if (x.A == 52)
            {
                result.Summary = new string('Я',450);
                result.Warnings.AddRange(Enumerable.Repeat("Замечание к каркасу",120));
            }
            return result;
        });
        try
        {
            window.Show();
            var write = Find<Button>(window,"Write");
            var confirm = Find<CheckBox>(window,"Confirm");
            var a = Find<TextBox>(window,"OffsetA");
            var frame = Find<ComboBox>(window,"FrameType");
            var concrete = Find<TextBox>(window,"Concrete");
            Check(!write.IsEnabled && calls == 0, "automatic calculation");
            Click(window,"Calculate");
            Check(input.FrameKey == "test" && input.Rbt == 1.4 && input.Rs == 435 && input.A == 50 && input.B == 100 &&
                input.Cover == 30 && input.Layers.Select(i=>i.Depth).SequenceEqual(new double[]{45,35,35,45}) &&
                input.Layers.All(i=>i.Diameter == 10),"incorrect defaults");
            Check(!write.IsEnabled && confirm.IsVisible && Find<TextBox>(window,"Warnings").IsVisible, "missing confirmation");
            Render(window,"opening-review.png");
            confirm.IsChecked = true;
            Click(window,"Larger");
            Click(window,"Smaller");
            Click(window,"Fit");
            Find<CheckBox>(window,"ShowTop").IsChecked = false;
            Check(write.IsEnabled && calls == 1,"visibility discarded the result");
            Find<ComboBox>(window,"FromBackground0").SelectedIndex = 0;
            Check(!write.IsEnabled && confirm.IsChecked == false && calls == 1, "stale result after background choice");
            concrete.Text = "1.25";
            Click(window,"Calculate");
            Check(input.Rbt == 1.25 && input.Layers[0].Depth == 50 && input.Layers[0].Diameter == 12 &&
                input.Layers.Skip(1).All(l=>l.Diameter == 10),"wrong background row");
            confirm.IsChecked = true;
            frame.SelectedValue = "long";
            Check(!write.IsEnabled && calls == 2, "stale result after frame choice");
            a.Text = "98";
            Click(window,"Calculate");
            Check(!write.IsEnabled && !confirm.IsVisible, "failed plan enabled");
            a.Text = "99";
            Click(window,"Calculate");
            Check(!write.IsEnabled && Find<TextBlock>(window,"Status").Text.Contains("Недостаточно") &&
                Find<TextBlock>(window,"Straight").Text == "—", "host exception");
            foreach (var bad in new[] {"", "0", "NaN", "1,2.4", "-5", "Infinity"})
            {
                a.Text = bad;
                Click(window,"Calculate");
                Check(!write.IsEnabled && calls == 4,"invalid input reached host");
            }
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            a.Text = "52";
            Click(window,"Calculate");
            HelpTests.Inspect(window,11);
            Check(Find<OpeningCanvas>(window,"Plan").ActualHeight > 90 && confirm.IsVisible &&
                Find<TextBox>(window,"Warnings").ExtentHeight > Find<TextBox>(window,"Warnings").ViewportHeight,
                "compact view lost preview or warnings");
        }
        finally { window.Close(); }
        int regrouped = 0, checkedPlans = 0;
        var dynamicGroups = new OpeningWindow(Sample(), x => { checkedPlans++; input = x; return Result(); });
        dynamicGroups.Regroup = gap =>
        {
            regrouped++;
            var sample = Sample();
            if (gap <= 120) { sample.Piers = 0; sample.Groups = 3; }
            return sample;
        };
        try
        {
            dynamicGroups.Show();
            var gapBox = Find<TextBox>(dynamicGroups, "GroupGap");
            var extension = Find<TextBox>(dynamicGroups, "Extension");
            var accept = Find<CheckBox>(dynamicGroups,"Confirm");
            var submit = Find<Button>(dynamicGroups,"Write");
            extension.Text = "700";
            Click(dynamicGroups, "Calculate");
            Check(input.MinExtension == 700 && input.GroupGap == 150 && checkedPlans == 1, "initial pier values");
            accept.IsChecked = true;
            Check(submit.IsEnabled, "initial approval");
            gapBox.Text = "120";
            Check(!submit.IsEnabled && accept.IsChecked == false, "gap changed after approval");
            Click(dynamicGroups, "Calculate");
            Check(regrouped == 1 && checkedPlans == 1 && !extension.IsVisible && !submit.IsEnabled, "review regroup");
            Click(dynamicGroups, "Calculate");
            Check(input.GroupGap == 120 && input.MinExtension == 0 && input.FrameKey == null, "hidden pier settings");
            gapBox.Text = "121";
            Click(dynamicGroups, "Calculate");
            Click(dynamicGroups, "Calculate");
            Check(regrouped == 2 && checkedPlans == 3 && input.MinExtension == 700 &&
                input.FrameKey == "test" && !submit.IsEnabled, "restore visible pier, require approval");
        }
        finally { dynamicGroups.Close(); }
        var missing = new OpeningWindow(new OpeningContext{ Piers=1 }, x=>Result());
        try { missing.Show(); Check(!Find<Button>(missing,"Calculate").IsEnabled, "missing family"); }
        finally { missing.Close(); }
        var onlyFrame = Sample();
        onlyFrame.Groups = 0;
        onlyFrame.Background = new List<LayerInput>[0];
        var frameOnly = new OpeningWindow(onlyFrame,x=>{input=x;return Result();});
        try
        {
            frameOnly.Show();
            Click(frameOnly,"Calculate");
            Check(input.Layers.Length == 0 && input.FrameKey == "test" && input.Rbt==1.4,"frame without outside bars");
        }
        finally { frameOnly.Close(); }
        var clear = new OpeningWindow(new OpeningContext(),x=>
        {
            input=x;
            return new OpeningPreview { CanApply = true, Replaced = 3 };
        });
        try
        {
            clear.Show();
            Click(clear,"Calculate");
            Check(input.Cover == 30 && input.FrameKey == null && input.Layers.Length == 0 &&
                !Find<Button>(clear,"Write").IsEnabled,"clean-up should require confirmation");
            Find<CheckBox>(clear,"Confirm").IsChecked = true;
            Check(Find<Button>(clear,"Write").IsEnabled,"clean-up blocked");
        }
        finally { clear.Close(); }
        Console.WriteLine("PASS WPF opening frame preview, source layers, stale edits, compact layout and confirmation");
    }
}
