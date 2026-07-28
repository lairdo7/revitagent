using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAgent.Addin.Bridge;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Dtos;

namespace RevitAgent.Addin.Services
{
    /// <summary>Executes declarative ElementQueryFilter queries. Read-only.</summary>
    public sealed class ElementQueryService
    {
        public const int AbsoluteMaxResults = 2000;

        /// <summary>Runs the query; returns matched elements (not yet truncated) plus filter descriptions.</summary>
        public (List<Element> Matches, List<string> FiltersApplied) Run(UIDocument uidoc, ElementQueryFilter filter)
        {
            var doc = uidoc.Document;
            var applied = new List<string>();

            FilteredElementCollector collector = CreateCollector(uidoc, doc, filter, applied);
            collector.WhereElementIsNotElementType();

            if (filter.FabricationOnly
                || !string.IsNullOrEmpty(filter.ServiceName)
                || !string.IsNullOrEmpty(filter.ServiceAbbreviation))
            {
                collector.OfClass(typeof(FabricationPart));
                applied.Add("class = FabricationPart");
            }

            var categories = ParseCategories(filter.Categories);
            if (categories.Count == 1)
            {
                collector.OfCategory(categories[0]);
                applied.Add($"category = {categories[0]}");
            }
            else if (categories.Count > 1)
            {
                collector.WherePasses(new ElementMulticategoryFilter(categories));
                applied.Add($"categories = {string.Join(",", categories)}");
            }

            IEnumerable<Element> results = collector;

            // Post-filters (evaluated lazily, in one pass).
            if (!string.IsNullOrEmpty(filter.FamilyName) || !string.IsNullOrEmpty(filter.TypeName))
            {
                applied.Add($"family/type = {filter.FamilyName}/{filter.TypeName}");
                results = results.Where(e =>
                {
                    var type = doc.GetElement(e.GetTypeId()) as ElementType;
                    if (type == null) return false;
                    if (!string.IsNullOrEmpty(filter.FamilyName)
                        && !string.Equals(type.FamilyName, filter.FamilyName, StringComparison.OrdinalIgnoreCase)) return false;
                    if (!string.IsNullOrEmpty(filter.TypeName)
                        && !string.Equals(type.Name, filter.TypeName, StringComparison.OrdinalIgnoreCase)) return false;
                    return true;
                });
            }

            if (!string.IsNullOrEmpty(filter.LevelName))
            {
                applied.Add($"level = {filter.LevelName}");
                var levelIds = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                    .Where(l => string.Equals(l.Name, filter.LevelName, StringComparison.OrdinalIgnoreCase))
                    .Select(l => l.Id).ToHashSet();
                if (levelIds.Count == 0)
                    throw new BridgeException(ErrorCodes.InvalidInput, $"No level named '{filter.LevelName}' exists.", "levelName");
                results = results.Where(e => levelIds.Contains(e.LevelId));
            }

            if (!string.IsNullOrEmpty(filter.WorksetName))
            {
                applied.Add($"workset = {filter.WorksetName}");
                if (!doc.IsWorkshared)
                    throw new BridgeException(ErrorCodes.InvalidInput,
                        "worksetName was specified but the document is not workshared.", "worksetName");
                var table = doc.GetWorksetTable();
                results = results.Where(e =>
                    string.Equals(table.GetWorkset(e.WorksetId)?.Name, filter.WorksetName, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrEmpty(filter.ServiceName) || !string.IsNullOrEmpty(filter.ServiceAbbreviation))
            {
                applied.Add($"service = {filter.ServiceName ?? filter.ServiceAbbreviation}");
                results = results.Where(e => MatchesService(e, filter.ServiceName, filter.ServiceAbbreviation));
            }

            if (filter.ParameterEquals != null)
            {
                applied.Add($"parameter {filter.ParameterEquals.Name ?? filter.ParameterEquals.BuiltInParameter} = '{filter.ParameterEquals.Value}'");
                results = results.Where(e => MatchesParameter(e, filter.ParameterEquals));
            }

            return (results.ToList(), applied);
        }

        private static FilteredElementCollector CreateCollector(
            UIDocument uidoc, Document doc, ElementQueryFilter filter, List<string> applied)
        {
            int scopes = 0;
            if (filter.ElementIds is { Count: > 0 }) scopes++;
            if (filter.SelectionOnly) scopes++;
            if (filter.ViewId.HasValue) scopes++;
            if (scopes > 1)
                throw new BridgeException(ErrorCodes.InvalidInput,
                    "elementIds, selectionOnly and viewId are mutually exclusive scopes.");

            if (filter.ElementIds is { Count: > 0 })
            {
                applied.Add($"elementIds ({filter.ElementIds.Count})");
                var ids = filter.ElementIds.Select(i => new ElementId(i)).ToList();
                return new FilteredElementCollector(doc, ids);
            }
            if (filter.SelectionOnly)
            {
                applied.Add("scope = current selection");
                var selection = uidoc.Selection.GetElementIds();
                if (selection.Count == 0)
                    throw new BridgeException(ErrorCodes.InvalidInput,
                        "selectionOnly was requested but nothing is selected in Revit.");
                return new FilteredElementCollector(doc, selection);
            }
            if (filter.ViewId.HasValue)
            {
                applied.Add($"scope = view {filter.ViewId.Value}");
                var view = doc.GetElement(new ElementId(filter.ViewId.Value)) as View;
                if (view == null)
                    throw new BridgeException(ErrorCodes.ElementNotFound, $"No view with id {filter.ViewId.Value}.", "viewId");
                return new FilteredElementCollector(doc, view.Id);
            }
            applied.Add("scope = whole model");
            return new FilteredElementCollector(doc);
        }

        private static List<BuiltInCategory> ParseCategories(List<string>? names)
        {
            var result = new List<BuiltInCategory>();
            if (names == null) return result;
            foreach (var name in names)
            {
                if (!Enum.TryParse<BuiltInCategory>(name, ignoreCase: false, out var category))
                    throw new BridgeException(ErrorCodes.InvalidInput,
                        $"'{name}' is not a valid BuiltInCategory name (expected e.g. 'OST_FabricationDuctwork').",
                        "categories");
                result.Add(category);
            }
            return result;
        }

        private static bool MatchesService(Element element, string? serviceName, string? abbreviation)
        {
            if (element is not FabricationPart) return false;
            if (!string.IsNullOrEmpty(serviceName))
            {
                var actual = element.get_Parameter(BuiltInParameter.FABRICATION_SERVICE_NAME)?.AsValueString()
                             ?? element.get_Parameter(BuiltInParameter.FABRICATION_SERVICE_NAME)?.AsString();
                if (!string.Equals(actual, serviceName, StringComparison.OrdinalIgnoreCase)) return false;
            }
            if (!string.IsNullOrEmpty(abbreviation))
            {
                var actual = element.get_Parameter(BuiltInParameter.FABRICATION_SERVICE_ABBREVIATION)?.AsValueString()
                             ?? element.get_Parameter(BuiltInParameter.FABRICATION_SERVICE_ABBREVIATION)?.AsString();
                if (!string.Equals(actual, abbreviation, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private static bool MatchesParameter(Element element, ParameterEqualsFilter filter)
        {
            Parameter? parameter = null;
            if (!string.IsNullOrEmpty(filter.BuiltInParameter))
            {
                if (Enum.TryParse<BuiltInParameter>(filter.BuiltInParameter, out var bip))
                    parameter = element.get_Parameter(bip);
            }
            else if (!string.IsNullOrEmpty(filter.Name))
            {
                parameter = element.LookupParameter(filter.Name);
            }
            if (parameter == null) return false;

            var raw = ParameterReader.ReadRaw(parameter);
            if (string.Equals(raw, filter.Value, StringComparison.OrdinalIgnoreCase)) return true;
            string? display = null;
            try { display = parameter.AsValueString(); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { }
            return string.Equals(display, filter.Value, StringComparison.OrdinalIgnoreCase);
        }
    }
}
