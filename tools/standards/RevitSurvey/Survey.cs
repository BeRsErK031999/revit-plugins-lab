using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace TrueBIM.RevitSurvey;

// Temporary development add-in. Never edit a project or save a document.
public sealed class Survey : IExternalApplication
{
    private string root;
    private readonly List<string> gaps = new();

    public Result OnStartup(UIControlledApplication app)
    {
        root = Environment.GetEnvironmentVariable("TRUEBIM_SURVEY_RUN");
        if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
            app.Idling += Inspect;
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication app)
    {
        app.Idling -= Inspect;
        return Result.Succeeded;
    }

    private void Inspect(object sender, IdlingEventArgs args)
    {
        var ui = (UIApplication)sender;
        ui.Idling -= Inspect;
        try
        {
            string file = Directory.GetFiles(root, "copy.*").Single();
            File.WriteAllText(Path.Combine(root, "started"), ui.Application.VersionNumber);
            if (Path.GetExtension(file).Equals(".rte", StringComparison.OrdinalIgnoreCase))
            {
                ReadAndClose(ui.Application.NewProjectDocument(file), ui.Application.VersionNumber);
            }
            else
            {
                using var options = new OpenOptions { DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets };
                var path = ModelPathUtils.ConvertUserVisiblePathToModelPath(file);
                ReadAndClose(ui.Application.OpenDocumentFile(path, options), ui.Application.VersionNumber);
            }
            File.WriteAllText(Path.Combine(root, "done"), "ok");
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(root, "failed"), ex.ToString());
        }
        if (ui.ActiveUIDocument == null && ui.Application.Documents.Size == 0)
        {
            var exit = RevitCommandId.LookupPostableCommandId(PostableCommand.ExitRevit);
            if (ui.CanPostCommand(exit)) ui.PostCommand(exit);
        }
    }

    private void ReadAndClose(Document doc, string year)
    {
        try
        {
            var parameters = new List<object>();
            if (doc.IsFamilyDocument)
            {
                foreach (FamilyParameter p in doc.FamilyManager.Parameters)
                    parameters.Add(new {
                        p.Definition.Name, Id = Id(p.Id), Guid = p.IsShared ? p.GUID.ToString() : null,
#if DATA_TYPES
                        DataType = p.Definition.GetDataType().TypeId,
#else
                        DataType = p.Definition.ParameterType.ToString(),
#endif
                        Binding = p.IsInstance ? "instance" : "type", p.Formula
                    });
            }
            else CollectBindings(doc, parameters);

            var schedules = new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule))
                .Cast<ViewSchedule>().Where(s => !s.IsTemplate && !s.IsTitleblockRevisionSchedule)
                .OrderBy(s => s.Name).Select(s => TryRead("schedule " + Id(s.Id), () => new
                {
                    s.Name, Id = Id(s.Id), TemplateId = Id(s.ViewTemplateId),
                    Main = Definition(doc, s.Definition),
                    Embedded = s.Definition.HasEmbeddedSchedule ? Definition(doc, s.Definition.EmbeddedDefinition) : null
                })).Where(x => x != null).ToArray();
            var families = new FilteredElementCollector(doc).OfClass(typeof(Family))
                .Cast<Family>().Select(f => new {
                    f.Name, Category = f.FamilyCategory?.Name,
                    Types = f.GetFamilySymbolIds().Select(id => doc.GetElement(id)?.Name).OrderBy(x => x).ToArray()
                }).OrderBy(f => f.Name).ToArray();
            var types = doc.IsFamilyDocument ? doc.FamilyManager.Types.Cast<FamilyType>().Select(t => t.Name).ToArray() : null;
            var report = new { Schema = 1, Revit = year, Parameters = parameters, Families = families,
                FamilyTypes = types, Schedules = schedules, Gaps = gaps };
#if NETFRAMEWORK
            string json = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(report);
#else
            string json = System.Text.Json.JsonSerializer.Serialize(report);
#endif
            File.WriteAllText(Path.Combine(root, "survey.json"), json);
        }
        finally { doc.Close(false); }
    }

    private static void CollectBindings(Document doc, List<object> parameters)
    {
        var iterator = doc.ParameterBindings.ForwardIterator();
        while (iterator.MoveNext())
        {
            if (iterator.Key is not InternalDefinition def || iterator.Current is not ElementBinding binding)
                continue;
            parameters.Add(new {
                def.Name, Id = Id(def.Id), Guid = Shared(doc, def.Id),
#if DATA_TYPES
                DataType = def.GetDataType().TypeId,
#else
                DataType = def.ParameterType.ToString(),
#endif
                Binding = binding is InstanceBinding ? "instance" : "type",
                Categories = binding.Categories.Cast<Category>().Select(c => c.Name).OrderBy(n => n).ToArray()
            });
        }
    }

    private object TryRead(string location, Func<object> read)
    {
        try { return read(); }
        catch (Exception ex)
        {
            gaps.Add(location + ": " + ex.Message);
            return null;
        }
    }

    private static long Id(ElementId id)
    {
#if LONG_IDS
        return id.Value;
#else
        return id.IntegerValue;
#endif
    }

    private static string Shared(Document doc, ElementId id) =>
        Id(id) > 0 ? (doc.GetElement(id) as SharedParameterElement)?.GuidValue.ToString() : null;

    private object Definition(Document doc, ScheduleDefinition d)
    {
        return new {
            CategoryId = Id(d.CategoryId), d.IsItemized, d.ShowGrandTotal, d.ShowHeaders, d.ShowTitle,
            Fields = d.GetFieldOrder().Select(id =>
            {
                var field = d.GetField(id);
                return new {
                    Key = id.IntegerValue, Name = field.GetName(), field.ColumnHeading, field.IsHidden,
                    Kind = field.FieldType.ToString(), Display = field.DisplayType.ToString(),
                    ParameterId = Id(field.ParameterId), Guid = Shared(doc, field.ParameterId),
                    field.IsCalculatedField, field.GridColumnWidth,
                    Combined = field.IsCombinedParameterField
                        ? TryRead("combined " + field.GetName(), () => field.GetCombinedParameters()
                            .Select(part => new {
                                Id = Id(part.ParamId), Guid = Shared(doc, part.ParamId),
                                part.Prefix, part.Suffix, part.Separator
                            }).ToArray()) : null
                };
            }).ToArray(),
            Filters = d.GetFilters().Select(f => new {
                Key = f.FieldId.IntegerValue, Kind = f.FilterType.ToString(), Value = FilterValue(f)
            }).ToArray(),
            Sort = d.GetSortGroupFields().Select(g => new {
                Key = g.FieldId.IntegerValue, Order = g.SortOrder.ToString(),
                g.ShowHeader, g.ShowFooter, g.ShowBlankLine
            }).ToArray()
        };
    }

    private static object FilterValue(ScheduleFilter f)
    {
        if (f.IsStringValue) return f.GetStringValue();
        if (f.IsDoubleValue) return f.GetDoubleValue();
        if (f.IsIntegerValue) return f.GetIntegerValue();
        if (f.IsElementIdValue) return Id(f.GetElementIdValue());
        return null;
    }
}
