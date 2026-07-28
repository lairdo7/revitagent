using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAgent.Addin.Bridge;
using RevitAgent.Addin.Services;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Dtos;

namespace RevitAgent.Addin.Handlers
{
    /// <summary>
    /// revit_compare_fabrication_parts — the discovery diff behind the
    /// "±4 in. w.g. → ±2 in. w.g." workflow. Reads everything accessible on two
    /// elements and reports only differing fields, each classified by writability
    /// (verified against the Revit 2026 API surface: Specification / ServiceId /
    /// InsulationSpecification / Material / ItemNumber / ProductListEntry / custom
    /// data are settable; Alias / ProductCode / pattern (CID) are ITM-owned).
    /// </summary>
    public sealed class CompareFabricationPartsHandler : IBridgeCommandHandler
    {
        private sealed class Args
        {
            public long ElementIdA { get; set; }
            public long ElementIdB { get; set; }
        }

        public string ToolName => ToolNames.CompareFabricationParts;
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var parsed = context.ParseArgs<Args>(args);
            var uidoc = DocumentInfoBuilder.RequireActiveDocument(app);
            var doc = uidoc.Document;
            var a = GetElementDetailsHandler.Resolve(doc, parsed.ElementIdA);
            var b = GetElementDetailsHandler.Resolve(doc, parsed.ElementIdB);
            context.AuditElementIds = new List<long> { parsed.ElementIdA, parsed.ElementIdB };

            var result = new ElementComparisonResult
            {
                ElementIdA = parsed.ElementIdA,
                ElementIdB = parsed.ElementIdB,
                SummaryA = SummaryBuilder.Describe(doc, a),
                SummaryB = SummaryBuilder.Describe(doc, b),
            };

            CompareParameters(a, b, "parameter", result);
            var typeA = doc.GetElement(a.GetTypeId()) as ElementType;
            var typeB = doc.GetElement(b.GetTypeId()) as ElementType;
            if (typeA != null && typeB != null && typeA.Id != typeB.Id)
                CompareParameters(typeA, typeB, "typeParameter", result);

            if (a is FabricationPart partA && b is FabricationPart partB)
            {
                CompareFabrication(doc, partA, partB, result);
            }
            else
            {
                result.Notes.Add("At least one element is not a FabricationPart; only parameters were compared.");
            }

            if (result.Differences.Count == 0)
                result.Notes.Add("No differences found in accessible parameters or fabrication data. " +
                                 "The distinguishing value may live in the external fabrication database (ITM content), " +
                                 "which the Revit API does not expose.");
            return result;
        }

        private static void CompareParameters(Element a, Element b, string source, ElementComparisonResult result)
        {
            var mapA = BuildParameterMap(a);
            var mapB = BuildParameterMap(b);
            foreach (var key in mapA.Keys.Union(mapB.Keys).OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                mapA.TryGetValue(key, out var pa);
                mapB.TryGetValue(key, out var pb);
                var va = pa?.RawValue;
                var vb = pb?.RawValue;
                if (string.Equals(va, vb, StringComparison.Ordinal)) continue;

                var readOnly = (pa?.IsReadOnly ?? true) && (pb?.IsReadOnly ?? true);
                result.Differences.Add(new FieldDifference
                {
                    Source = source,
                    FieldName = pa?.Name ?? pb?.Name ?? key,
                    StableId = key,
                    ValueA = pa?.DisplayValue ?? va,
                    ValueB = pb?.DisplayValue ?? vb,
                    Writability = readOnly ? Writability.NotSafelySupported : Writability.DirectlySupported,
                    WritabilityReason = readOnly
                        ? "Parameter is read-only through the Revit API on both elements."
                        : "Writable instance/type parameter (Parameter.Set inside a transaction).",
                });
            }
        }

        private static Dictionary<string, ParameterData> BuildParameterMap(Element element)
        {
            var map = new Dictionary<string, ParameterData>(StringComparer.Ordinal);
            foreach (var p in ParameterReader.ReadAll(element, asTypeParameters: false))
            {
                var key = p.BuiltInParameter != null ? "bip:" + p.BuiltInParameter
                    : p.SharedParameterGuid != null ? "guid:" + p.SharedParameterGuid
                    : "name:" + p.Name;
                map[key] = p;
            }
            return map;
        }

        private static void CompareFabrication(Document doc, FabricationPart a, FabricationPart b, ElementComparisonResult result)
        {
            var fabA = FabricationReader.Read(doc, a);
            var fabB = FabricationReader.Read(doc, b);

            void Diff(string name, string? va, string? vb, Writability w, string reason)
            {
                if (!string.Equals(va, vb, StringComparison.Ordinal))
                    result.Differences.Add(new FieldDifference
                    {
                        Source = "fabrication",
                        FieldName = name,
                        StableId = "fab:" + name,
                        ValueA = va,
                        ValueB = vb,
                        Writability = w,
                        WritabilityReason = reason,
                    });
            }

            Diff("Specification",
                Render(fabA.SpecificationName, a.Specification), Render(fabB.SpecificationName, b.Specification),
                Writability.SupportedWithLimitations,
                "FabricationPart.Specification is settable via the API. Pressure class typically lives here. " +
                "Changing it can alter gauge, seams, connectors and costing — a dry run + validation is mandatory " +
                "(use revit_propose_parameter_change on the corresponding built-in parameter, or a dedicated spec-change tool).");
            Diff("Service",
                Render(fabA.ServiceName, fabA.ServiceId), Render(fabB.ServiceName, fabB.ServiceId),
                Writability.SupportedWithLimitations,
                "FabricationPart.ServiceId is settable, but service compatibility must be verified first.");
            Diff("InsulationSpecification",
                Render(fabA.InsulationSpecificationName, a.InsulationSpecification),
                Render(fabB.InsulationSpecificationName, b.InsulationSpecification),
                Writability.SupportedWithLimitations,
                "FabricationPart.InsulationSpecification is settable via the API.");
            Diff("Material", fabA.Material, fabB.Material, Writability.SupportedWithLimitations,
                "FabricationPart.Material is settable (fabrication material id), affects gauge/costing.");
            Diff("ItemNumber", fabA.ItemNumber, fabB.ItemNumber, Writability.DirectlySupported,
                "FabricationPart.ItemNumber is a writable string property.");
            Diff("ProductListEntry",
                fabA.ProductListEntry.ToString(CultureInfo.InvariantCulture),
                fabB.ProductListEntry.ToString(CultureInfo.InvariantCulture),
                Writability.SupportedWithLimitations,
                "Settable only among the entries the product list defines for the pattern.");
            Diff("Alias", fabA.Alias, fabB.Alias, Writability.RequiresFabricationDatabase,
                "FabricationPart.Alias is READ-ONLY in the Revit API; it comes from the ITM content. " +
                "Changing it means editing the fabrication database (Administrator scope, backup required).");
            Diff("ProductCode", fabA.ProductCode, fabB.ProductCode, Writability.RequiresFabricationDatabase,
                "FabricationPart.ProductCode is read-only; owned by the ITM/product data.");
            Diff("Pattern (CID)",
                fabA.PatternNumber?.ToString(CultureInfo.InvariantCulture),
                fabB.PatternNumber?.ToString(CultureInfo.InvariantCulture),
                Writability.NotSafelySupported,
                "The pattern number identifies the ITM geometry itself; parts with different patterns are different products.");

            // Custom data (by id).
            var customA = fabA.CustomData.ToDictionary(c => c.CustomDataId);
            var customB = fabB.CustomData.ToDictionary(c => c.CustomDataId);
            foreach (var id in customA.Keys.Union(customB.Keys).OrderBy(i => i))
            {
                customA.TryGetValue(id, out var ca);
                customB.TryGetValue(id, out var cb);
                if (string.Equals(ca?.Value, cb?.Value, StringComparison.Ordinal)) continue;
                result.Differences.Add(new FieldDifference
                {
                    Source = "customData",
                    FieldName = ca?.Name ?? cb?.Name ?? $"customData:{id}",
                    StableId = $"customData:{id}",
                    ValueA = ca?.Value,
                    ValueB = cb?.Value,
                    Writability = Writability.DirectlySupported,
                    WritabilityReason = "Per-part fabrication custom data is writable via SetPartCustomData (Text/Integer/Real).",
                });
            }

            // Dimensions (by name).
            var dimsA = fabA.Dimensions.GroupBy(d => d.Name).ToDictionary(g => g.Key, g => g.First());
            var dimsB = fabB.Dimensions.GroupBy(d => d.Name).ToDictionary(g => g.Key, g => g.First());
            foreach (var name in dimsA.Keys.Union(dimsB.Keys).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                dimsA.TryGetValue(name, out var da);
                dimsB.TryGetValue(name, out var db);
                var va = da?.CalculatedValue ?? da?.Value?.ToString("R", CultureInfo.InvariantCulture);
                var vb = db?.CalculatedValue ?? db?.Value?.ToString("R", CultureInfo.InvariantCulture);
                if (string.Equals(va, vb, StringComparison.Ordinal)) continue;
                var modifiable = (da?.IsModifiable ?? false) && !(da?.IsCalculated ?? true);
                result.Differences.Add(new FieldDifference
                {
                    Source = "dimension",
                    FieldName = name,
                    StableId = "dim:" + name,
                    ValueA = va,
                    ValueB = vb,
                    Writability = modifiable ? Writability.SupportedWithLimitations : Writability.NotSafelySupported,
                    WritabilityReason = modifiable
                        ? "Modifiable fabrication dimension (SetDimensionValue); geometry will change."
                        : "Calculated or non-modifiable dimension.",
                });
            }
        }

        private static string? Render(string? name, int id) =>
            name == null ? id.ToString(CultureInfo.InvariantCulture) : $"{name} [{id}]";
    }
}
