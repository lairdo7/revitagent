using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Fabrication;
using RevitAgent.Contracts.Dtos;

namespace RevitAgent.Addin.Services
{
    /// <summary>
    /// Reads fabrication data from FabricationPart elements. Every member used here
    /// was verified against RevitAPI.dll 2026 (see docs/tool-catalog.md and the
    /// discovery notes): ServiceId/Specification/InsulationSpecification/Material/
    /// ItemNumber/ProductListEntry are settable; Alias/ProductCode/ItemCustomId are
    /// read-only (owned by the ITM / fabrication database).
    /// </summary>
    public static class FabricationReader
    {
        public static FabricationPartData Read(Document doc, FabricationPart part)
        {
            var config = FabricationConfiguration.GetFabricationConfiguration(doc);

            var data = new FabricationPartData
            {
                ServiceId = part.ServiceId,
                ServiceName = SafeString(() => part.ServiceName),
                ServiceAbbreviation = SafeString(() => part.ServiceAbbreviation),
                PatternNumber = part.ItemCustomId,
                ProductCode = SafeString(() => part.ProductCode),
                ItemNumber = SafeString(() => part.ItemNumber),
                Alias = SafeString(() => part.Alias),
                Size = SafeString(() => part.Size) ?? SafeString(() => part.OverallSize),
                IsAStraight = part.IsAStraight(),
                IsATap = part.IsATap(),
                IsAHanger = part.IsAHanger(),
                ProductListEntry = part.ProductListEntry,
            };

            if (config != null)
            {
                data.SpecificationName = SafeString(() => config.GetSpecificationName(part.Specification));
                data.InsulationSpecificationName =
                    SafeString(() => config.GetInsulationSpecificationName(part.InsulationSpecification));
                data.Material = SafeString(() => config.GetMaterialName(part.Material));
            }

            ReadDimensions(part, data);
            ReadCustomData(config, part, data);
            ReadConnectors(part, data);
            return data;
        }

        private static void ReadDimensions(FabricationPart part, FabricationPartData data)
        {
            foreach (FabricationDimensionDefinition dim in part.GetDimensions())
            {
                var entry = new FabricationDimensionData
                {
                    Name = dim.Name,
                    UnitType = dim.UnitType.ToString(),
                    IsModifiable = dim.IsModifiable,
                };
                try
                {
                    if (part.IsDimensionCalculated(dim))
                    {
                        entry.IsCalculated = true;
                        entry.CalculatedValue = part.GetCalculatedDimensionValue(dim);
                    }
                    else
                    {
                        entry.Value = part.GetDimensionValue(dim);
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    entry.CalculatedValue = "(unavailable)";
                }
                data.Dimensions.Add(entry);
            }
        }

        private static void ReadCustomData(FabricationConfiguration? config, FabricationPart part, FabricationPartData data)
        {
            if (config == null) return;
            foreach (int customId in config.GetAllPartCustomData())
            {
                if (!part.HasCustomData(customId)) continue;
                var entry = new FabricationCustomDataEntry
                {
                    CustomDataId = customId,
                    Name = SafeString(() => config.GetPartCustomDataName(customId)) ?? $"customData:{customId}",
                };
                try
                {
                    var type = config.GetPartCustomDataType(customId);
                    entry.ValueType = type.ToString();
                    switch (type)
                    {
                        case FabricationCustomDataType.Text:
                            entry.Value = part.GetPartCustomDataText(customId);
                            break;
                        case FabricationCustomDataType.Integer:
                            entry.Value = part.GetPartCustomDataInteger(customId).ToString(CultureInfo.InvariantCulture);
                            break;
                        case FabricationCustomDataType.Real:
                            entry.Value = part.GetPartCustomDataReal(customId).ToString("R", CultureInfo.InvariantCulture);
                            break;
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    entry.Value = null;
                }
                data.CustomData.Add(entry);
            }
        }

        private static void ReadConnectors(FabricationPart part, FabricationPartData data)
        {
            var manager = part.ConnectorManager;
            if (manager == null) return;
            foreach (Connector connector in manager.Connectors)
            {
                var entry = new ConnectorData
                {
                    Index = connector.Id,
                    Shape = connector.Shape.ToString(),
                    Domain = connector.Domain.ToString(),
                    IsConnected = connector.IsConnected,
                };
                try
                {
                    var origin = connector.Origin;
                    entry.X = origin.X; entry.Y = origin.Y; entry.Z = origin.Z;
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException) { /* non-point connector */ }

                if (connector.IsConnected)
                {
                    foreach (Connector reference in connector.AllRefs)
                    {
                        var owner = reference.Owner;
                        if (owner != null && owner.Id != part.Id && owner is not MEPSystem)
                        {
                            entry.ConnectedToElementId = owner.Id.Value;
                            break;
                        }
                    }
                }
                data.Connectors.Add(entry);
            }
        }

        private static string? SafeString(System.Func<string?> read)
        {
            try
            {
                var value = read();
                return string.IsNullOrEmpty(value) ? null : value;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return null;
            }
        }
    }
}
