#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.Structures.UI.OpeningReview;
using static TrueBIM.Structures.Revit.OpeningReview.SlabGeometry;

namespace TrueBIM.Structures.Revit.OpeningReview;

[Transaction(TransactionMode.Manual)]
public sealed class SlabOpeningsCommand : IExternalCommand
{
    internal static OpeningResult Calculate(Floor floor, XYZ axis, OpeningInput input, string? approved)
    {
        RebarWriter.RequireOpeningHost(floor);
        var geometry = new SlabGeometry(floor, axis);
        var plan = new SlabOpeningPlan(floor, geometry, input.GroupGap);
        var settings = new OpeningSettings(input.A, input.B, input.Cover, input.Rs, input.Rbt,
            input.Layers.Select(l => new OpeningLayer(l.Diameter, l.Depth)).ToArray())
        {
            GroupGap = input.GroupGap, MinExtension = input.MinExtension,
            FrameType = string.IsNullOrEmpty(input.FrameKey) ? null : floor.Document.GetElement(input.FrameKey) as FamilySymbol
        };
        return SlabOpeningService.Evaluate(floor, geometry, settings, plan, approved);
    }

    private static OpeningContext Read(Floor floor, XYZ axis) => ReadAtGap(floor, axis, 150);

    private static OpeningContext ReadAtGap(Floor floor, XYZ axis, double gap)
    {
        RebarWriter.RequireOpeningHost(floor);
        var g = new SlabGeometry(floor, axis);
        var plan = new SlabOpeningPlan(floor, g, gap);
        var context = new OpeningContext
        {
            Caption = $"Плита {floor.Id.NumericValue()} · {floor.Name} · {g.Thickness/Mm:0.#} мм",
            GroupGap = gap,
            ConcreteB40 = Regex.IsMatch(floor.Name, @"(?i)(?:^|\W)[BВ]40(?:\W|$)"),
            Holes = plan.HoleCount, Groups = plan.Groups.Count, Piers = plan.Piers.Count,
            Notice = "Буквы — вдоль выбранного ребра. Цифры — поперёк."
        };
        if (context.Groups > 0)
            context.Background = SlabOpeningService.ReadLayers(floor, g)
                .Select(list => list.Select(l => new LayerInput(l.Diameter, l.Depth)).ToList()).ToArray();
        if (context.Piers > 0)
        {
            using var types = new FilteredElementCollector(floor.Document);
            foreach (var symbol in types.OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .Where(OpeningPierFrames.IsMetreType)
                .OrderByDescending(s => s.FamilyName.IndexOf("каркас", StringComparison.OrdinalIgnoreCase) >= 0)
                .ThenBy(s => s.FamilyName).ThenBy(s => s.Name))
                context.FrameTypes.Add(symbol.UniqueId, symbol.FamilyName + " · " + symbol.Name);
            context.PreviousFrameKey = OpeningPierFrames.PreviousDefault(floor)?.UniqueId;
        }
        var projection = new SlabOpeningService.Projection(g);
        foreach (var loop in g.Loops)
        {
            var outer = loop.IsCounterclockwise(g.N);
            context.Paths.Add(projection.Path(outer ? PathKind.Concrete : PathKind.Hole,
                loop.SelectMany(c => c.Tessellate().Skip(1)), outer ? "Граница плиты" : "Граница выреза"));
        }
        foreach (var pair in plan.Piers)
            context.Paths.Add(projection.Path(PathKind.Pier, new[] { pair.Pier.First, pair.Pier.Second },
                $"Перешеек {pair.Pier.Width / Mm:0.##} мм"));
        return context;
    }

    public Floor? SelectedFloor { get; set; }
    public Dictionary<string, string>? OpeningInputs { get; set; }

    public Result Execute(ExternalCommandData command, ref string message, ElementSet elements)
    {
        const string title = "TrueBIM · КР · Обрамление отверстий";
        try
        {
            var app = command.Application;
            var ui = app.ActiveUIDocument;
            if (ui == null || ui.Document.IsFamilyDocument || ui.Document.IsLinked || ui.Document.IsReadOnly)
                throw new InvalidOperationException("Откройте редактируемый проект с плитой.");
            if (App.Active != null || AtomicUpdate.IsPending)
                throw new InvalidOperationException("Завершите редактирование плиты и предыдущую операцию Revit.");
            var doc = ui.Document;
            var floor = SelectedFloor ?? SlabSelection.PickFloor(ui);
            if (!floor.IsValidObject || !floor.Document.Equals(doc)) return Result.Cancelled;
            var uid = floor.UniqueId;
            var axis = SlabSelection.PickEdge(ui, floor, "Укажите прямое ребро или грань плиты вдоль буквенных осей").Direction;
            var draft = App.Settings.For(doc.GetHashCode());
            if (OpeningInputs != null) draft.ShareOpeningInputs(OpeningInputs);
            var context = ReadAtGap(floor, axis, draft.OpeningGap);
            Floor Current()
            {
                if (app.ActiveUIDocument?.Document.Equals(doc) != true || doc.GetElement(uid) is not Floor current)
                    throw new InvalidOperationException("Активная плита изменилась. Выберите основание заново.");
                return current;
            }

            OpeningInput? request = null;
            string? signature = null;
            ExceptionDispatchInfo? fatal = null;
            OpeningWindow? window = null;
            OpeningPreview Preview(OpeningInput input)
            {
                request = null;
                signature = null;
                if (fatal != null) fatal.Throw();
                try
                {
                    var trial = Calculate(Current(), axis, input, null);
                    if (trial.View.CanApply) { request = input; signature = trial.Signature; }
                    return trial.View;
                }
                catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.RegenerationFailedException || AtomicUpdate.IsPending)
                {
                    fatal = ExceptionDispatchInfo.Capture(ex);
                    window!.Dispatcher.BeginInvoke(new Action(window.Close));
                    throw;
                }
            }

            window = new OpeningWindow(context, Preview, draft) { Regroup = gap => ReadAtGap(Current(), axis, gap) };
            new WindowInteropHelper(window).Owner = app.MainWindowHandle;
            bool apply = window.ShowDialog() == true;
            fatal?.Throw();
            if (!apply || request == null || signature == null) return Result.Cancelled;
            var result = Calculate(Current(), axis, request, signature).View;
            TaskDialog.Show(title, $"{context.Caption}. Форма 000 — {result.Straight}, форма 200 — {result.Bends}, каркасы — {result.Frames}.\n" + result.Summary);
            return Result.Succeeded;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
        catch (InvalidOperationException failure)
        {
            TaskDialog.Show(title, failure.Message);
            return Result.Cancelled;
        }
        catch (Exception ex)
        {
            Log.Error("slab.openings", ex);
            message = "Не удалось выполнить обрамление. " + ex.Message;
            return Result.Failed;
        }
    }
}
