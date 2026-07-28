using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Fabrication;
using Autodesk.Revit.UI;
using RevitAgent.Addin.Bridge;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Dtos;
using RevitAgent.Core.Util;

namespace RevitAgent.Addin.Services
{
    /// <summary>Builds DocumentInfo snapshots and centralizes "active document or throw".</summary>
    public static class DocumentInfoBuilder
    {
        /// <summary>Returns the active UIDocument or throws NO_ACTIVE_DOCUMENT.</summary>
        public static UIDocument RequireActiveDocument(UIApplication app)
        {
            var uidoc = app.ActiveUIDocument;
            if (uidoc?.Document == null) throw BridgeException.NoActiveDocument();
            if (uidoc.Document.IsFamilyDocument)
                throw new BridgeException(ErrorCodes.NoActiveDocument,
                    "The active document is a family, not a project. Open a project document.");
            return uidoc;
        }

        public static string PathHash(Document doc) =>
            Hashing.ShortSha256(string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName);

        public static DocumentInfo Build(UIApplication app, DataPolicy policy)
        {
            var uidoc = RequireActiveDocument(app);
            var doc = uidoc.Document;

            var info = new DocumentInfo
            {
                Title = doc.Title,
                PathName = policy == DataPolicy.Full ? doc.PathName : null,
                PathHash = PathHash(doc),
                IsWorkshared = doc.IsWorkshared,
                IsDetached = doc.IsDetached,
                IsCloudModel = doc.IsModelInCloud,
                IsFamilyDocument = doc.IsFamilyDocument,
                IsModified = doc.IsModified,
                RevitVersionBuild = app.Application.VersionNumber + " (" + app.Application.VersionBuild + ")",
            };

            var activeView = uidoc.ActiveView;
            if (activeView != null)
            {
                info.ActiveViewName = activeView.Name;
                info.ActiveViewId = activeView.Id.Value;
            }

            var lengthOptions = doc.GetUnits().GetFormatOptions(SpecTypeId.Length);
            info.LengthDisplayUnit = lengthOptions.GetUnitTypeId().TypeId;

            var linkCollector = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance));
            info.LoadedLinkCount = linkCollector.GetElementCount();

            info.HasFabricationConfiguration =
                FabricationConfiguration.GetFabricationConfiguration(doc) != null;

            if (string.IsNullOrEmpty(doc.PathName))
                info.Warnings.Add("The document has never been saved; element references will not survive a reopen.");

            return info;
        }
    }
}
