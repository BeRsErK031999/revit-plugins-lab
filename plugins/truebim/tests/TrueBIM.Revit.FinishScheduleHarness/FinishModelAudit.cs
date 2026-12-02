using System.IO;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using TrueBIM.App.Modules.FinishSchedule.Models;
using TrueBIM.App.Modules.FinishSchedule.Revit;
using TrueBIM.App.Modules.FinishSchedule.Services;
using TrueBIM.App.Services;
using TrueBIM.App.Services.Logging;

namespace TrueBIM.Revit.FinishScheduleHarness;

internal sealed class FinishModelAudit(Action<string> progress) : ITrueBimLogger
{
    private readonly List<string> passed = [];

    public void Run(Document document, string reportPath)
    {
        bool optionalSchedule = Environment.GetEnvironmentVariable("TRUEBIM_FINISH_HARNESS_CASE") == "optional-schedule";
        if (!optionalSchedule) WriteGeometryAudit(document, reportPath);
        new FinishScheduleDefaultParameterService(this).CreateOrUpdate(document.Application, document);
        FinishScheduleSettings defaults = FinishScheduleSettings.CreateDefault() with
        {
            DescriptionParameter = ParameterReference.BuiltIn("Имя типа", (long)BuiltInParameter.SYMBOL_NAME_PARAM,
                ParameterBindingKind.Type, ParameterStorageKind.String),
            WriteOwnership = true,
            ScheduleName = "TrueBIM — проверка полной площади"
        };
        FinishScheduleSettings settings = new FinishSchedulePreferredParameterResolver(
            new FinishScheduleParameterOptionService(new ParameterCatalogMatcher())).Resolve(defaults,
            new ParameterCatalogService(this).Collect(document), ParameterCatalogService.TargetCategories);
        FinishSchedulePreviewService service = new(new FinishElementCollector(this),
            new FinishSchedulePreviewBuilder(new RoomScopeService(), new FinishClassificationService()), this);
        if (optionalSchedule)
        {
            VerifyOptionalSchedule(document, service, settings);
            File.WriteAllText(reportPath + ".checks.json", new JavaScriptSerializer().Serialize(passed));
            return;
        }
        FinishScheduleCalculationResult calculation = service.BuildDetailed(document, settings);
        JavaScriptSerializer serializer = new() { MaxJsonLength = int.MaxValue, RecursionLimit = 100 };
        object report = new
        {
            Settings = settings,
            Calculation = new
            {
                Rooms = calculation.Collection.Rooms,
                ClassifiedElements = calculation.Build.Classification.Elements,
                Types = calculation.Collection.Types.Values.ToArray(),
                calculation.Quantities,
                calculation.RoomSnapshots,
                Groups = calculation.Aggregation?.Groups,
                calculation.Preview.Performance
            },
            Elements = calculation.Collection.Walls.Concat(calculation.Collection.Floors).Concat(calculation.Collection.Ceilings)
                .Select(candidate =>
                {
                    Element element = document.GetElement(new ElementId((int)candidate.ElementId));
                    Element type = document.GetElement(element.GetTypeId());
                    return new
                    {
                        candidate.ElementId, candidate.TypeId, Category = candidate.PhysicalCategory.ToString(),
                        TypeName = type.Name, LevelId = element.LevelId.IntegerValue,
                        Area = (element.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED)?.AsDouble() ?? 0) * 0.09290304,
                        candidate.Bounds,
                        Parameters = element.Parameters.Cast<Parameter>().Where(p => p.StorageType == StorageType.String)
                            .Select(p => new { Name = p.Definition.Name, Value = p.AsString() }).ToArray(),
                        TypeParameters = type.Parameters.Cast<Parameter>().Where(p => p.StorageType == StorageType.String)
                            .Select(p => new { Name = p.Definition.Name, Value = p.AsString() }).ToArray()
                    };
                }).ToArray()
        };
        File.WriteAllText(reportPath + ".audit.json", serializer.Serialize(report));
        progress("Audit written: " + reportPath + ".audit.json");
        VerifyQuantities(document, calculation);
        VerifyFilterDeletion(document);
        VerifyRoomHeight(document, service, settings, calculation, reportPath, serializer);
        VerifySchedule(document, service, settings, calculation, reportPath);
        VerifyOwnershipStage(document, service, settings);
        VerifyReportedManualNumbers(document, service, settings, reportPath, serializer);
        File.WriteAllText(reportPath + ".checks.json", serializer.Serialize(passed));
    }

    private void VerifyReportedManualNumbers(Document document, FinishSchedulePreviewService service,
        FinishScheduleSettings settings, string reportPath, JavaScriptSerializer serializer)
    {
        progress("Checking reported manual numbers 301 -> 802 and 213 -> 320 on the 18 reported walls.");
        int[] walls301 = [2430782, 2431152, 2431231, 2431326];
        int[] walls213 = [2444996, 2445234, 2445351, 2445442, 2445498, 2445544, 2445594,
            2445695, 2445806, 2445851, 2445891, 2445976, 2446027, 2446080];
        HashSet<long> reportedIds = walls301.Concat(walls213).Select(id => (long)id).ToHashSet();
        using TransactionGroup group = new(document, "Reported manual numbers regression");
        group.Start();
        try
        {
            FinishScheduleSettings sourceSettings = settings with
            {
                DescriptionParameter = ParameterReference.Shared("• Состав",
                    new Guid("e66886f1-e6bd-4d49-bb16-ef925b0ed41a"), 240032,
                    ParameterBindingKind.Type, ParameterStorageKind.String)
            };
            FinishScheduleWriteWorkflow workflow = new(service, new RoomFinishWriteValueBuilder(), new FinishOwnershipValueBuilder(),
                new RoomFinishParameterWriter(new FinishParameterChangePlanner()), new FinishOwnershipWriter(new FinishParameterChangePlanner()),
                new FinishRoomSchedulePlanBuilder(), new FinishRoomScheduleBuilder(new FinishScheduleMetadataService(), this), this);
            FinishScheduleWriteResult initial = workflow.Apply(document, workflow.Prepare(document, sourceSettings));
            Check(initial.Succeeded, "Reported scenario starts from an automatically assigned model using composition descriptions");
            ViewSchedule initialSchedule = (ViewSchedule)document.GetElement(new ElementId((int)initial.Schedule!.ScheduleId));
            string initialText = ScheduleText(initialSchedule);
            File.WriteAllText(reportPath + ".manual-before.txt", initialText);
            FinishScheduleSettings readSettings = sourceSettings with { WriteOwnership = false };
            FinishScheduleCalculationResult baseline = service.BuildDetailed(document, readSettings);
            Check(!baseline.Collection.Rooms.Any(room => room.Number is "802" or "320"),
                "Original model has no room numbered 802 or 320");
            Check(baseline.Quantities.Occurrences.Count(item => reportedIds.Contains(item.ElementId)) == 18,
                "All 18 reported walls are included before manual edits");
            double reportedArea = baseline.Quantities.Occurrences.Where(item => reportedIds.Contains(item.ElementId))
                .Sum(item => item.AreaSquareMeters);
            using (Transaction edit = new(document, "Set reported manual wall numbers"))
            {
                edit.Start();
                foreach (int id in walls301.Concat(walls213))
                    document.GetElement(new ElementId(id)).LookupParameter(readSettings.Walls.OwnershipParameter!.Name)
                        .Set(walls301.Contains(id) ? "802" : "320");
                edit.Commit();
            }

            FinishScheduleCalculationResult missing = service.BuildDetailed(document, readSettings);
            FinishGeometryWarning[] reportedWarnings = missing.Quantities.Warnings
                .Where(warning => warning.ElementId.HasValue && reportedIds.Contains(warning.ElementId.Value)).ToArray();
            Check(reportedWarnings.Length == 18
                && reportedWarnings.All(warning => warning.Code == FinishGeometryWarningCode.StoredOwnershipUnresolved),
                "Changing only ownership to absent rooms reproduces all 18 reported exclusions");
            Check(Math.Abs(baseline.Quantities.Occurrences.Sum(item => item.AreaSquareMeters)
                - missing.Quantities.Occurrences.Sum(item => item.AreaSquareMeters) - reportedArea) < 1e-6,
                "Excluded area equals exactly the sum of the 18 reported wall areas");
            FinishScheduleUserNotice missingNotice = new FinishScheduleUserNoticeBuilder().BuildPreview(missing.Preview, readSettings);
            File.WriteAllText(reportPath + ".manual-missing-notice.json", serializer.Serialize(missingNotice));
            Check(missingNotice.WarningItems.Any(item => item.Contains("«802»") && item.Contains("не найдено"))
                && missingNotice.WarningItems.Any(item => item.Contains("«320»") && item.Contains("не найдено"))
                && !missingNotice.WarningItems.Any(item => item.Contains("Геометрических замечаний")),
                "User notice reports the absent numbers instead of generic geometry concerns");
            FinishScheduleWriteResult missingResult = workflow.Apply(document, workflow.Prepare(document, readSettings));
            string missingText = ScheduleText(initialSchedule);
            File.WriteAllText(reportPath + ".manual-missing.txt", missingText);
            Check(missingResult.Succeeded && missingResult.AppliedOwnershipValues == 0 && missingResult.AppliedRoomValues > 0
                && initialText != missingText, "Absent-room scenario updates actual room values and the existing live schedule");

            using (Transaction edit = new(document, "Renumber actual rooms as well"))
            {
                edit.Start();
                ((Room)document.GetElement(new ElementId(2064420))).Number = "802";
                ((Room)document.GetElement(new ElementId(2308808))).Number = "320";
                edit.Commit();
            }
            FinishScheduleCalculationResult renamed = service.BuildDetailed(document, readSettings);
            foreach (FinishOccurrence original in baseline.Quantities.Occurrences.Where(item => reportedIds.Contains(item.ElementId)))
            {
                FinishOccurrence current = renamed.Quantities.Occurrences.Single(item => item.ElementId == original.ElementId);
                Check(current.RoomId == original.RoomId && Math.Abs(current.AreaSquareMeters - original.AreaSquareMeters) < 1e-8,
                    $"Renumbered room restores reported wall {original.ElementId} with its full native area");
            }
            Check(renamed.Quantities.CacheMetrics == FinishGeometryCacheMetrics.Empty,
                "Reported renumbering scenario needs no room or element geometry");
            FinishScheduleWriteResult renamedResult = workflow.Apply(document, workflow.Prepare(document, readSettings));
            string renamedText = ScheduleText(initialSchedule);
            File.WriteAllText(reportPath + ".manual-renamed.txt", renamedText);
            Check(renamedResult.Succeeded && renamedResult.AppliedOwnershipValues == 0
                && renamedText.Contains("802") && renamedText.Contains("320") && renamedText != missingText,
                "Renumbered rooms and restored areas reach the actual live schedule without rewriting ownership");
            Check(walls301.Concat(walls213).All(id => document.GetElement(new ElementId(id))
                .LookupParameter(readSettings.Walls.OwnershipParameter!.Name).AsString() == (walls301.Contains(id) ? "802" : "320")),
                "All 18 manual ownership values survive schedule creation");
            File.WriteAllText(reportPath + ".manual-summary.json", serializer.Serialize(new
            {
                ReportedWallCount = reportedIds.Count, ExcludedWallAreaSquareMeters = reportedArea,
                BaselineWalls = baseline.Preview.Quantities!.Walls,
                MissingWalls = missing.Preview.Quantities!.Walls,
                MissingRoomValuesWritten = missingResult.AppliedRoomValues,
                RenamedWalls = renamed.Preview.Quantities!.Walls,
                RenamedRoomValuesWritten = renamedResult.AppliedRoomValues
            }));
        }
        finally
        {
            group.RollBack();
        }
    }

    private void VerifyOwnershipStage(Document document, FinishSchedulePreviewService service, FinishScheduleSettings settings)
    {
        progress("Checking stored ownership, manual edits and assignment rollback.");
        using TransactionGroup group = new(document, "Stored ownership regression");
        group.Start();
        try
        {
            FinishScheduleWriteWorkflow workflow = new(service, new RoomFinishWriteValueBuilder(), new FinishOwnershipValueBuilder(),
                new RoomFinishParameterWriter(new FinishParameterChangePlanner()), new FinishOwnershipWriter(new FinishParameterChangePlanner()),
                new FinishRoomSchedulePlanBuilder(), new FinishRoomScheduleBuilder(new FinishScheduleMetadataService(), this), this);
            FinishScheduleSettings readSettings = settings with { WriteOwnership = false };
            FinishScheduleCalculationResult baseline = service.BuildDetailed(document, readSettings);
            Check(baseline.Quantities.CacheMetrics == FinishGeometryCacheMetrics.Empty,
                "Stored ownership mode never requests room or element geometry");
            Check(baseline.OwnershipTargets!.Targets.Count == 0, "Stored ownership mode has no assignment targets");
            foreach (FinishPreviewCategory category in new[] { FinishPreviewCategory.Walls, FinishPreviewCategory.Floors, FinishPreviewCategory.Ceilings })
            {
                FinishOccurrence original = baseline.Quantities.Occurrences.First(item => item.Category == category);
                FinishRoomCandidateSnapshot targetRoom = baseline.Build.RoomScope.SelectedRooms
                    .First(room => room.ElementId != original.RoomId && !string.IsNullOrWhiteSpace(room.Number)
                        && baseline.Collection.Rooms.Count(other => other.Number == room.Number) == 1);
                ParameterReference ownershipReference = category switch
                {
                    FinishPreviewCategory.Walls => settings.Walls.OwnershipParameter!,
                    FinishPreviewCategory.Floors => settings.Floors.OwnershipParameter!,
                    _ => settings.Ceilings.OwnershipParameter!
                };
                Parameter ownership = document.GetElement(new ElementId((int)original.ElementId)).LookupParameter(ownershipReference.Name);
                string previousOwnership = ownership.AsString();
                using (Transaction edit = new(document, "Manual ownership edit"))
                {
                    edit.Start();
                    ownership.Set(targetRoom.Number);
                    edit.Commit();
                }

                FinishScheduleCalculationResult manual = service.BuildDetailed(document, readSettings);
                FinishOccurrence moved = manual.Quantities.Occurrences.Single(item => item.ElementId == original.ElementId);
                Check(moved.RoomId == targetRoom.ElementId && Math.Abs(moved.AreaSquareMeters - original.AreaSquareMeters) < 1e-8,
                    $"{category}: manual ownership moves the full element area to the selected room");
                double Before(long roomId) => baseline.Quantities.Occurrences
                    .Where(item => item.RoomId == roomId && item.Category == category).Sum(item => item.AreaSquareMeters);
                double After(long roomId) => manual.Quantities.Occurrences
                    .Where(item => item.RoomId == roomId && item.Category == category).Sum(item => item.AreaSquareMeters);
                Check(Math.Abs(After(original.RoomId) - (Before(original.RoomId) - original.AreaSquareMeters)) < 1e-7
                    && Math.Abs(After(targetRoom.ElementId) - (Before(targetRoom.ElementId) + original.AreaSquareMeters)) < 1e-7,
                    $"{category}: source and target room totals follow the manual assignment");
                FinishScheduleWritePreview preview = workflow.Prepare(document, readSettings);
                Check(preview.OwnershipPlan.Changes.Count == 0, $"{category}: unchecked mode plans no ownership writes");
                FinishScheduleWriteResult result = workflow.Apply(document, preview);
                Check(result.Status == FinishScheduleWriteStatus.Applied && result.AppliedOwnershipValues == 0
                    && ownership.AsString() == targetRoom.Number, $"{category}: schedule creation preserves the manual ownership");
                foreach (FinishParameterTargetValue expected in new RoomFinishWriteValueBuilder().Build(readSettings, manual.Aggregation!).Targets)
                {
                    string actual = document.GetElement(new ElementId((int)expected.ElementId)).LookupParameter(expected.Reference.Name).AsString();
                    Check(FinishParameterValueComparison.AreEqual(actual, expected.Value),
                        $"{category}: written room {expected.ElementId}, {expected.Role} uses stored ownership");
                }

                using (Transaction restore = new(document, "Restore ownership fixture"))
                {
                    restore.Start();
                    ownership.Set(previousOwnership);
                    restore.Commit();
                }
            }

            // Force a stale assignment plan: failed assignment must not publish a schedule.
            Parameter wallOwnership = document.GetElement(new ElementId(2421343)).LookupParameter(settings.Walls.OwnershipParameter!.Name);
            using (Transaction edit = new(document, "Manual wall reassignment"))
            {
                edit.Start();
                wallOwnership.Set("213");
                edit.Commit();
            }
            FinishScheduleWritePreview autoPreview = workflow.Prepare(document, settings);
            Check(autoPreview.OwnershipPlan.Changes.Any(change => change.ElementId == 2421343 && change.IsRequired),
                "Automatic assignment is a required stage before room outputs");
            int scheduleCount = new FilteredElementCollector(document).OfClass(typeof(ViewSchedule)).GetElementCount();
            using (Transaction edit = new(document, "Change assignment after preview"))
            {
                edit.Start();
                wallOwnership.Set("QA-CHANGED");
                edit.Commit();
            }
            FinishScheduleWriteResult failed = workflow.Apply(document, autoPreview);
            Check(failed.Status == FinishScheduleWriteStatus.Failed && wallOwnership.AsString() == "QA-CHANGED"
                && new FilteredElementCollector(document).OfClass(typeof(ViewSchedule)).GetElementCount() == scheduleCount,
                "Failed ownership write rolls back the workflow and creates no schedule");
            FinishScheduleWriteResult automatic = workflow.Apply(document, workflow.Prepare(document, settings));
            Check(automatic.Status == FinishScheduleWriteStatus.Applied && wallOwnership.AsString() == "211",
                "Checked mode overwrites manual ownership using geometry");
            FinishScheduleCalculationResult actualCalculation = service.BuildDetailed(document, readSettings);
            foreach (FinishParameterTargetValue expected in new RoomFinishWriteValueBuilder().Build(readSettings, actualCalculation.Aggregation!).Targets)
            {
                string actual = document.GetElement(new ElementId((int)expected.ElementId)).LookupParameter(expected.Reference.Name).AsString();
                Check(FinishParameterValueComparison.AreEqual(actual, expected.Value),
                    $"Automatic mode room {expected.ElementId}, {expected.Role} agrees with the recorded ownership");
            }
        }
        finally
        {
            group.RollBack();
        }
    }

    private void VerifyQuantities(Document document, FinishScheduleCalculationResult calculation)
    {
        Check(calculation.Quantities.Occurrences.Count > 0, "Model has calculated finish elements");
        Check(calculation.Quantities.Occurrences.GroupBy(item => item.ElementId).All(group => group.Count() == 1),
            "Each finish element has exactly one owner and is counted once");
        Check(calculation.Quantities.Occurrences.All(item => Math.Abs(item.AreaSquareMeters
            - document.GetElement(new ElementId((int)item.ElementId)).get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED).AsDouble() * 0.09290304) < 1e-6),
            "Every occurrence equals the full native Revit area");
        foreach (int id in new[] { 2445594, 2445806, 2445891 })
            Check(calculation.Quantities.Occurrences.Single(item => item.ElementId == id).RoomId == 2308808,
                $"Reported wall {id} belongs to room 213, not platform 210");
        Check(calculation.Quantities.Occurrences.Single(item => item.ElementId == 2421343).RoomId == 2002199,
            "Reported wall 2421343 belongs to room 211, not platform 210");
        Check(Math.Round(calculation.Quantities.Occurrences.Where(item => item.RoomId == 2026734
            && item.Category == FinishPreviewCategory.Walls).Sum(item => item.AreaSquareMeters), 2) == 172.01,
            "Room 101 walls equal the user's control schedule: 172.01 square meters");
        Check(calculation.Quantities.Occurrences.Single(item => item.ElementId == 2341307).RoomId == 1936556,
            "Wall 2341307 (34.96 square meters) belongs only to room 106");
        Check(calculation.Quantities.Occurrences.Single(item => item.ElementId == 2366558).RoomId == 1936520,
            "Wall 2366558 (42.56 square meters) belongs only to room 129");
        Check(calculation.Quantities.Occurrences.Single(item => item.ElementId == 1956941).RoomId == 2257169,
            "Complex floor 1956941 belongs to room 201 and uses its full area");
        Check(new[] { 2409164, 2409963, 2410218, 2410686, 2410728 }.All(id =>
                calculation.Quantities.Occurrences.Single(item => item.ElementId == id).RoomId == 2257169),
            "Five previously missed window reveals belong to room 201");
        Check(new[] { 2416714, 2417028 }.All(id => calculation.Quantities.Occurrences.Single(item => item.ElementId == id).RoomId == 2002325),
            "Window reveals of room 204 remain on their own storey");
        foreach (RoomFinishSnapshot room in calculation.RoomSnapshots!.Rooms)
        {
            Check(Math.Abs(room.Ceilings.Items.Sum(item => item.AreaSquareMeters)
                - calculation.Quantities.Occurrences.Where(item => item.RoomId == room.RoomId && item.Category == FinishPreviewCategory.Ceilings)
                    .Sum(item => item.AreaSquareMeters)) < 1e-6, "Ceiling quantity reaches room snapshot " + room.Identifier);
        }
        FinishRoomCandidateSnapshot room211 = calculation.Build.RoomScope.SelectedRooms.Single(room => room.Number == "211");
        Check(calculation.Quantities.Occurrences.Any(item => item.RoomId == room211.ElementId && item.Category == FinishPreviewCategory.Ceilings),
            "Room 211 has a ceiling occurrence");
        FinishAggregatedGroup group211 = calculation.Aggregation!.Groups.Single(group => group.RoomIds.Contains(room211.ElementId));
        Check(group211.Ceilings.Items.Count > 0 && group211.Output.Ceilings!.AreaText != "—", "Room 211 ceiling reaches schedule output");
    }

    private void VerifyRoomHeight(Document document, FinishSchedulePreviewService service, FinishScheduleSettings settings,
        FinishScheduleCalculationResult baseline, string reportPath, JavaScriptSerializer serializer)
    {
        long roomId = baseline.Build.RoomScope.SelectedRooms.Single(room => room.Number == "101").ElementId;
        Room room = (Room)document.GetElement(new ElementId((int)roomId));
        List<object> variants = [];
        FinishOccurrence[]? first = null;
        foreach (double height in new[] { 2438.4, 6000.0 })
        {
            using TransactionGroup group = new(document, "Temporary room height regression");
            group.Start();
            using (Transaction transaction = new(document, "Change room 101 height"))
            {
                transaction.Start();
                room.get_Parameter(BuiltInParameter.ROOM_UPPER_LEVEL).Set(room.LevelId);
                room.get_Parameter(BuiltInParameter.ROOM_UPPER_OFFSET).Set(height / 304.8);
                transaction.Commit();
            }
            FinishScheduleCalculationResult variant = service.BuildDetailed(document, settings);
            FinishOccurrence[] current = variant.Quantities.Occurrences.Where(item => item.RoomId == roomId)
                .OrderBy(item => item.ElementId).ToArray();
            variants.Add(new { HeightMillimeters = height, Occurrences = current });
            if (first is not null)
                Check(first.Select(item => (item.ElementId, item.AreaSquareMeters)).SequenceEqual(
                    current.Select(item => (item.ElementId, item.AreaSquareMeters))), "Room 101 full finish set and areas are invariant at 2438.4 and 6000 mm");
            first = current;
            group.RollBack();
        }
        File.WriteAllText(reportPath + ".heights.json", serializer.Serialize(variants));
    }

    private void VerifyFilterDeletion(Document document)
    {
        using TransactionGroup group = new(document, "Disposable filter management regression");
        group.Start();
        try
        {
            ParameterFilterElement remove, keep, foreign;
            ViewPlan view = new FilteredElementCollector(document).OfClass(typeof(ViewPlan))
                .Cast<ViewPlan>().First(candidate => !candidate.IsTemplate);
            using (Transaction transaction = new(document, "Create disposable filters"))
            {
                transaction.Start();
                ElementParameterFilter rule = new(ParameterFilterRuleFactory.CreateEqualsRule(
#if REVIT2023_OR_GREATER
                    new ElementId(BuiltInParameter.ALL_MODEL_MARK), "QA-FILTER"));
#else
                    new ElementId(BuiltInParameter.ALL_MODEL_MARK), "QA-FILTER", false));
#endif
                ElementId[] categories = [new(BuiltInCategory.OST_Walls)];
                string suffix = Guid.NewGuid().ToString("N");
                remove = ParameterFilterElement.Create(document, "BIM_F_Delete_" + suffix, categories, rule);
                keep = ParameterFilterElement.Create(document, "BIM_F_Keep_" + suffix, categories, rule);
                foreign = ParameterFilterElement.Create(document, "UserFilter_" + suffix, categories, rule);
                view.AddFilter(remove.Id);
                view.AddFilter(keep.Id);
                transaction.Commit();
            }
            var service = new TrueBIM.App.Modules.BimTools.ColorByParameter.Services.OwnedViewFilterService();
            var rows = service.Collect(document);
            Check(rows.Any(row => row.Id == remove.Id.IntegerValue && row.Rule.Contains("QA-FILTER")
                    && row.Categories.Contains(Category.GetCategory(document, BuiltInCategory.OST_Walls).Name)),
                "Filter table reads real category and rule value");
            Check(rows.All(row => row.Id != foreign.Id.IntegerValue), "Filter table excludes unrelated filters");
            ElementId deletedId = remove.Id;
            Check(service.Delete(document, [deletedId.IntegerValue, foreign.Id.IntegerValue, deletedId.IntegerValue]) == 1,
                "Batch deletion revalidates ownership and deduplicates selection");
            Check(document.GetElement(deletedId) is null && !view.GetFilters().Contains(deletedId),
                "Selected filter is deleted from project and attached view");
            Check(document.GetElement(keep.Id) is not null && view.GetFilters().Contains(keep.Id)
                    && document.GetElement(foreign.Id) is not null,
                "Unselected and unrelated filters are retained");
        }
        finally { group.RollBack(); }
    }

    private void VerifyOptionalSchedule(Document document, FinishSchedulePreviewService service, FinishScheduleSettings settings)
    {
        FinishScheduleWriteWorkflow workflow = new(service, new RoomFinishWriteValueBuilder(), new FinishOwnershipValueBuilder(),
            new RoomFinishParameterWriter(new FinishParameterChangePlanner()), new FinishOwnershipWriter(new FinishParameterChangePlanner()),
            new FinishRoomSchedulePlanBuilder(), new FinishRoomScheduleBuilder(new FinishScheduleMetadataService(), this), this);
        FinishScheduleWritePreview initial = workflow.Prepare(document, settings);
        FinishScheduleWriteResult created = workflow.Apply(document, initial);
        Check(created.Succeeded && created.Schedule is not null, "Enabled option creates a room schedule");
        ViewSchedule schedule = (ViewSchedule)document.GetElement(RevitElementIds.Create(created.Schedule!.ScheduleId));
        long roomId = initial.Calculation!.RoomScope.SelectedRooms.First().ElementId;
        Room room = (Room)document.GetElement(RevitElementIds.Create(roomId));
        Parameter output = RevitFinishParameterAccess.FindParameter(room, settings.RoomListOutputParameter!)!;
        string expected = output.AsString();
        using (Transaction transaction = new(document, "Change a calculated room parameter"))
        {
            transaction.Start();
            output.Set("QA-ROOM-OUTPUT");
            transaction.Commit();
        }
        Check(ScheduleText(schedule).Contains("QA-ROOM-OUTPUT"), "Existing schedule displays the edited parameter");
        HashSet<ElementId> ScheduleIds() => new(new FilteredElementCollector(document).OfClass(typeof(ViewSchedule)).ToElementIds());
        HashSet<ElementId> existing = ScheduleIds();
        FinishScheduleSettings roomsOnly = settings with { CreateSchedule = false, WriteOwnership = false, ScheduleName = string.Empty };
        FinishScheduleWritePreview preview = workflow.Prepare(document, roomsOnly);
        Check(preview.CanApply && preview.Schedule.Plan is null, "Disabled option prepares room data without a schedule name or plan");
        FinishScheduleWriteResult updated = workflow.Apply(document, preview);
        Check(updated.Succeeded && updated.Schedule is null && updated.AppliedRoomValues > 0 && output.AsString() == expected,
            $"Disabled option restores calculated room data (room ID {roomId})");
        Check(existing.SetEquals(ScheduleIds()) && !ScheduleText(schedule).Contains("QA-ROOM-OUTPUT"),
            "Existing schedule reflects the room update and all schedule IDs are preserved");
        FinishScheduleWriteResult repeated = workflow.Apply(document, workflow.Prepare(document, roomsOnly));
        Check(repeated.Status == FinishScheduleWriteStatus.NoChanges && repeated.Schedule is null && existing.SetEquals(ScheduleIds()),
            "Repeating a room-only run with matching values adds no schedule");
        FinishScheduleWriteResult next = workflow.Apply(document, workflow.Prepare(document, settings with { WriteOwnership = false }));
        Check(next.Succeeded && next.Schedule is not null && next.Schedule.ScheduleName != schedule.Name
            && existing.Add(RevitElementIds.Create(next.Schedule.ScheduleId)) && existing.SetEquals(ScheduleIds()),
            "Re-enabling the option adds exactly one new uniquely named schedule");
    }

    private void VerifySchedule(Document document, FinishSchedulePreviewService service, FinishScheduleSettings settings,
        FinishScheduleCalculationResult calculation, string reportPath)
    {
        FinishScheduleMetadataService metadata = new();
        Dictionary<ElementId, string> previous = new FilteredElementCollector(document).OfClass(typeof(ViewSchedule))
            .Cast<ViewSchedule>().Where(metadata.IsManaged).ToDictionary(schedule => schedule.Id, ScheduleText);
        FinishRoomScheduleBuilder builder = new(new FinishScheduleMetadataService(), this);
        int parameterCount = new FilteredElementCollector(document).OfClass(typeof(ParameterElement)).GetElementCount();
        FinishScheduleWriteWorkflow workflow = new(service, new RoomFinishWriteValueBuilder(), new FinishOwnershipValueBuilder(),
            new RoomFinishParameterWriter(new FinishParameterChangePlanner()), new FinishOwnershipWriter(new FinishParameterChangePlanner()),
            new FinishRoomSchedulePlanBuilder(), builder, this);
        FinishScheduleWritePreview preview = workflow.Prepare(document, settings);
        FinishScheduleWriteResult result = workflow.Apply(document, preview);
        File.WriteAllText(reportPath + ".write.json", new JavaScriptSerializer().Serialize(result));
        Check(result.Schedule is not null, "Model schedule created");
        Room paddingRoom = (Room)document.GetElement(new ElementId((int)calculation.Build.RoomScope.SelectedRooms
            .Single(room => room.Number == "210").ElementId));
        string expectedPadding = calculation.Aggregation!.RoomOutputs[paddingRoom.Id.IntegerValue].Floors!.AreaText;
        string storedPadding = paddingRoom.LookupParameter(settings.Floors.OutputAreaParameter!.Name).AsString();
        Check(storedPadding.Replace("\r\n", "\n") == expectedPadding.Replace("\r\n", "\n"),
            "Revit retains leading and trailing area alignment lines for room 210");
        ViewSchedule first = (ViewSchedule)document.GetElement(new ElementId((int)result.Schedule!.ScheduleId));
        Check(!metadata.IsSnapshot(first), "New schedule reads live configured parameters without snapshot metadata");
        Check(new FilteredElementCollector(document).OfClass(typeof(ParameterElement)).GetElementCount() == parameterCount,
            "First run does not create history parameters");
        Check(first.Definition.GetFieldOrder().Select(id => first.Definition.GetField(id))
            .Where(field => !field.IsHidden).All(field => !(document.GetElement(field.ParameterId)?.Name.StartsWith("TrueBIM • Отделка ") ?? false)),
            "Schedule fields do not use a per-release parameter pack");
        string firstText = ScheduleText(first);
        ViewSheet sheet;
        ScheduleSheetInstance placement;
        using (Transaction transaction = new(document, "Temporary schedule visual verification"))
        {
            transaction.Start();
            sheet = ViewSheet.Create(document, ElementId.InvalidElementId);
            placement = ScheduleSheetInstance.Create(document, sheet.Id, first.Id, XYZ.Zero);
            transaction.Commit();
        }
        using (TableData data = first.GetTableData())
        using (TableSectionData header = data.GetSectionData(SectionType.Header))
            File.WriteAllText(reportPath + ".layout.json", new JavaScriptSerializer().Serialize(
                Enumerable.Range(header.FirstRowNumber, header.NumberOfRows).Select(row => new
                {
                    Row = row, HeightMillimeters = header.GetRowHeight(row) * 304.8,
                    Cells = Enumerable.Range(header.FirstColumnNumber, header.NumberOfColumns).Select(column => new
                    {
                        Column = column, Text = first.GetCellText(SectionType.Header, row, column),
                        Font = header.GetTableCellStyle(row, column).FontName,
                        Size = header.GetTableCellStyle(row, column).TextSize
                    }).ToArray()
                }).ToArray()));
        foreach (KeyValuePair<ElementId, string> old in previous)
        {
            string after = ScheduleText((ViewSchedule)document.GetElement(old.Key));
            File.WriteAllText(reportPath + ".legacy-" + old.Key.IntegerValue + ".before.txt", old.Value);
            File.WriteAllText(reportPath + ".legacy-" + old.Key.IntegerValue + ".after.txt", after);
            if (metadata.IsSnapshot((ViewSchedule)document.GetElement(old.Key)))
                Check(ContentLines(after).SequenceEqual(ContentLines(old.Value)),
                    "Legacy archived schedule is untouched: " + old.Key.IntegerValue);
        }
        using (TableData table = first.GetTableData())
        using (TableSectionData header = table.GetSectionData(SectionType.Header))
        using (TableCellStyle style = header.GetTableCellStyle(0, 0))
            Check(new[] { style.BorderTopLineStyle, style.BorderBottomLineStyle, style.BorderLeftLineStyle, style.BorderRightLineStyle }
                .All(id => id == ElementId.InvalidElementId), "Native schedule title has no borders");
        File.WriteAllText(reportPath + ".schedule.txt", firstText);
        foreach (FinishAggregatedGroup group in calculation.Aggregation!.Groups.Where(group => group.Ceilings.Items.Count > 0))
            Check(HasCeilingRow(first, group),
                "Ceiling group appears in the native schedule: " + group.Output.RoomList);
        FinishScheduleWritePreview secondPreview = workflow.Prepare(document, settings);
        File.WriteAllText(reportPath + ".repeat-changes.json", new JavaScriptSerializer().Serialize(new
        {
            Rooms = secondPreview.RoomPlan.Changes, Ownership = secondPreview.OwnershipPlan.Changes
        }));
        Check(secondPreview.TotalChangeCount == 0, "Repeated calculation does not rewrite unchanged parameters");
        FinishScheduleWriteResult second = workflow.Apply(document, secondPreview);
        Check(second.Schedule is not null && second.Schedule.ScheduleId != result.Schedule.ScheduleId,
            "Repeated run creates a separate standardized schedule");
        Check(ScheduleText(first) == firstText, "Same input leaves existing live schedule values unchanged");
        Check(new FilteredElementCollector(document).OfClass(typeof(ParameterElement)).GetElementCount() == parameterCount,
            "Repeated run does not create history parameters");
        Room liveRoom = (Room)document.GetElement(new ElementId((int)calculation.Build.RoomScope.SelectedRooms[0].ElementId));
        using (Transaction transaction = new(document, "Verify live schedule binding"))
        {
            transaction.Start();
            liveRoom.LookupParameter(settings.RoomListOutputParameter!.Name)!.Set("QA-LIVE-PARAMETER");
            document.Regenerate();
            Check(ScheduleText(first).Contains("QA-LIVE-PARAMETER"), "New schedule reflects edits to the configured room parameter");
            transaction.RollBack();
        }
        Check(document.GetElement(placement.Id) is ScheduleSheetInstance preserved
              && preserved.ScheduleId == first.Id && preserved.OwnerViewId == sheet.Id
              && preserved.Point.IsAlmostEqualTo(XYZ.Zero), "Previous version retains its placement on the sheet");
        ImageExportOptions export = new()
        {
            FilePath = reportPath + ".sheet", ExportRange = ExportRange.SetOfViews,
            HLRandWFViewsFileType = ImageFileType.PNG, ShadowViewsFileType = ImageFileType.PNG,
            ImageResolution = ImageResolution.DPI_150, ZoomType = ZoomFitType.FitToPage, PixelSize = 9000
        };
        export.SetViewsAndSheets(new List<ElementId> { sheet.Id });
        document.ExportImage(export);
        Check(true, "Native schedule sheet exported for visual verification");
    }

    private static bool HasCeilingRow(ViewSchedule schedule, FinishAggregatedGroup group)
    {
        using TableData table = schedule.GetTableData();
        using TableSectionData section = table.GetSectionData(SectionType.Body);
        for (int row = section.FirstRowNumber; row <= section.LastRowNumber; row++)
            if (schedule.GetCellText(SectionType.Body, row, 0) == group.Output.RoomList
                && Normalize(schedule.GetCellText(SectionType.Body, row, 4)) == Normalize(group.Output.Ceilings!.AreaText))
                return true;
        return false;
    }

    private static string Normalize(string value) => value.Replace("\r\n", "\n").Replace('\u00a0', ' ').Trim();

    private static IEnumerable<string> ContentLines(string value) => Normalize(value).Split('\n')
        .Where(line => !string.IsNullOrWhiteSpace(line));

    private static void WriteGeometryAudit(Document document, string reportPath)
    {
        using FinishRoomGeometryCache cache = new(document);
        object[] rooms = new[] { 2257169, 2026734, 2002199, 2304268, 2308808 }.Select(id =>
        {
            cache.TryGet(id, out FinishRoomGeometryData? geometry, out _);
            using SpatialElementBoundaryOptions options = new() { SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish };
            return (object)new
            {
                Id = id,
                CreatedPhase = geometry!.Room.CreatedPhaseId.IntegerValue,
                RoomPhase = geometry.Room.get_Parameter(BuiltInParameter.ROOM_PHASE_ID)?.AsElementId().IntegerValue,
                Faces = geometry!.Solid.Faces.OfType<PlanarFace>().Select(face => new
                {
                    Area = face.Area * 0.09290304,
                    Normal = Point(face.FaceNormal), Origin = Point(face.Origin),
                    Vertices = face.GetEdgesAsCurveLoops().Select(loop => loop.Select(curve => Point(curve.GetEndPoint(0))).ToArray()).ToArray()
                }).ToArray(),
                Boundaries = geometry.Room.GetBoundarySegments(options).Select(loop => loop.Select(segment => new
                {
                    Element = segment.ElementId.IntegerValue,
                    Start = Point(segment.GetCurve().GetEndPoint(0)), End = Point(segment.GetCurve().GetEndPoint(1))
                }).ToArray()).ToArray()
            };
        }).ToArray();
        FinishElementGeometryCache elements = new(document);
        object[] solids = new[] { 1956941, 2409164, 2416714, 2822885, 2466464, 2445594, 2445806, 2445891, 2421343 }.Select(id => (object)new
        {
            Id = id,
            Faces = elements.Get(id).Geometry!.Solids.SelectMany(solid => solid.Faces.OfType<PlanarFace>()).Select(face => new
            {
                Area = face.Area * 0.09290304, Normal = Point(face.FaceNormal), Origin = Point(face.Origin),
                Vertices = face.GetEdgesAsCurveLoops().Select(loop => loop.Select(curve => Point(curve.GetEndPoint(0))).ToArray()).ToArray()
            }).ToArray()
        }).ToArray();
        object[] openings = new FilteredElementCollector(document).OfCategory(BuiltInCategory.OST_Windows)
            .OfType<FamilyInstance>().Select(window =>
            {
                BoundingBoxXYZ box = window.get_BoundingBox(null);
                return (object)new
                {
                    Id = window.Id.IntegerValue, From = window.FromRoom?.Number, To = window.ToRoom?.Number,
                    Min = Point(box.Min), Max = Point(box.Max), Host = window.Host?.Id.IntegerValue,
                    HostType = window.Host?.GetType().Name, Width = (window.Host as Wall)?.Width,
                    Orientation = window.Host is Wall host ? Point(host.Orientation) : Point(window.FacingOrientation),
                    CreatedPhase = window.CreatedPhaseId.IntegerValue
                };
            }).ToArray();
        using SpatialElementBoundaryOptions boundaryOptions = new() { SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish };
        object[] footprints = new FilteredElementCollector(document).OfCategory(BuiltInCategory.OST_Rooms).OfType<Room>()
            .Where(room => room.Area > 1e-8).Select(room => (object)new
            {
                Id = room.Id.IntegerValue, room.Number, Level = room.LevelId.IntegerValue,
                Loops = room.GetBoundarySegments(boundaryOptions).Select(loop => loop
                    .SelectMany(segment => segment.GetCurve().Tessellate().Select(Point)).ToArray()).ToArray()
            }).ToArray();
        File.WriteAllText(reportPath + ".geometry.json", new JavaScriptSerializer { MaxJsonLength = int.MaxValue }
            .Serialize(new { Rooms = rooms, Elements = solids, Openings = openings, Footprints = footprints }));
    }

    private static double[] Point(XYZ point) => [point.X, point.Y, point.Z];

    private static string ScheduleText(ViewSchedule schedule)
    {
        schedule.RefreshData();
        using TableData table = schedule.GetTableData();
        List<string> values = [];
        foreach (SectionType type in new[] { SectionType.Header, SectionType.Body })
        {
            using TableSectionData section = table.GetSectionData(type);
            for (int row = section.FirstRowNumber; row <= section.LastRowNumber; row++)
                for (int column = section.FirstColumnNumber; column <= section.LastColumnNumber; column++)
                {
                    TableMergedCell merged = section.GetMergedCell(row, column);
                    values.Add(merged.Top == row && merged.Left == column ? schedule.GetCellText(type, row, column) : string.Empty);
                }
        }
        return string.Join("\n", values);
    }

    private void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        passed.Add(message);
        progress("PASS " + message);
    }

    public void Info(string message) => progress(message);
    public void Warning(string message) => progress(message);
    public void Error(string message, Exception? exception = null) => progress(message + " " + exception);
}
