using Autodesk.Revit.DB;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Dtos;

namespace RevitAgent.Addin.Services
{
    /// <summary>Maps a Revit element to the compact ElementSummary DTO.</summary>
    public sealed class SummaryBuilder
    {
        private readonly DataPolicy _policy;

        public SummaryBuilder(DataPolicy policy) => _policy = policy;

        public ElementSummary Build(Document doc, Element element, bool includeBoundingBox = false)
        {
            var summary = new ElementSummary
            {
                ElementId = element.Id.Value,
                UniqueId = element.UniqueId,
                Category = element.Category?.Name,
                Name = element.Name,
                IsFabricationPart = element is FabricationPart,
            };

            var type = doc.GetElement(element.GetTypeId()) as ElementType;
            if (type != null)
            {
                summary.FamilyName = type.FamilyName;
                summary.TypeName = type.Name;
            }

            if (element.LevelId != ElementId.InvalidElementId)
                summary.LevelName = (doc.GetElement(element.LevelId) as Level)?.Name;

            if (doc.IsWorkshared && element.WorksetId != WorksetId.InvalidWorksetId)
            {
                var workset = doc.GetWorksetTable().GetWorkset(element.WorksetId);
                summary.WorksetName = workset?.Name;
                if (_policy == DataPolicy.Full)
                {
                    var tooltip = WorksharingUtils.GetWorksharingTooltipInfo(doc, element.Id);
                    summary.OwnedBy = string.IsNullOrEmpty(tooltip.Owner) ? null : tooltip.Owner;
                }
            }

            if (element is FabricationPart part)
            {
                summary.FabricationServiceName =
                    element.get_Parameter(BuiltInParameter.FABRICATION_SERVICE_NAME)?.AsValueString()
                    ?? element.get_Parameter(BuiltInParameter.FABRICATION_SERVICE_NAME)?.AsString();
                summary.FabricationServiceAbbreviation =
                    element.get_Parameter(BuiltInParameter.FABRICATION_SERVICE_ABBREVIATION)?.AsValueString()
                    ?? element.get_Parameter(BuiltInParameter.FABRICATION_SERVICE_ABBREVIATION)?.AsString();
            }

            if (includeBoundingBox)
            {
                var box = element.get_BoundingBox(null);
                if (box != null)
                {
                    summary.BoundingBox = new BoundingBoxDto
                    {
                        MinX = box.Min.X, MinY = box.Min.Y, MinZ = box.Min.Z,
                        MaxX = box.Max.X, MaxY = box.Max.Y, MaxZ = box.Max.Z,
                    };
                }
            }

            return summary;
        }

        /// <summary>One-line description used in plans and skip lists.</summary>
        public static string Describe(Document doc, Element element)
        {
            var type = doc.GetElement(element.GetTypeId()) as ElementType;
            var typePart = type == null ? "" : $" ({type.FamilyName}: {type.Name})";
            return $"{element.Category?.Name ?? "?"} {element.Id.Value}{typePart}";
        }
    }
}
