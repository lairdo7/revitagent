using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevitAgent.Addin.Handlers;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;
using RevitAgent.Core.Planning;
using RevitAgent.Core.Scheduling;

namespace RevitAgent.Addin.Services
{
    /// <summary>
    /// Executes a spool-package plan: creates the assembly, stamps SpoolName on member
    /// parts, generates assembly views + part-list schedule, and lays everything out on
    /// a new sheet. The whole package is one TransactionGroup — creation is
    /// all-or-nothing for the assembly/members (rollback on failure), while individual
    /// view/schedule/sheet artifacts are best-effort (a failed artifact is reported and
    /// skipped, it does not destroy the spool). Plan-based rollback is NOT offered for
    /// creation ops; the group assimilates to a single Revit Undo entry instead.
    /// </summary>
    internal static class SpoolPackageExecutor
    {
        /// <summary>StableFieldId marking a plan change as spool membership (not a parameter).</summary>
        public const string MemberStableId = "spool:member";

        public static ExecutionReport Run(Document doc, StoredPlan stored, string transactionName)
        {
            var plan = stored.Plan;
            var spec = plan.SpoolPackage!;
            var report = new ExecutionReport
            {
                PlanId = plan.PlanId,
                CorrelationId = plan.CorrelationId,
                TransactionName = transactionName,
                RollbackAvailable = false, // creation ops roll back via Revit Undo, not compensating plans
            };

            using var group = new TransactionGroup(doc, transactionName);
            if (group.Start() != TransactionStatus.Started)
                throw new Bridge.BridgeException(ErrorCodes.TransactionFailed,
                    "Could not start the transaction group (document busy or read-only).");

            try
            {
                // The Revit SDK assembly workflow requires AssemblyInstance.Create to COMMIT
                // before the instance can be renamed or have views created (it is not valid
                // until its creation transaction ends) — same class of constraint as the
                // two-phase disconnect/reconnect split in ExecutePlanHandler. Hence three
                // transactions inside the one group: T1 create, T2 name + spool stamps,
                // T3 views/schedule/sheet.
                var failureCollector = new CollectingFailuresPreprocessor();
                AssemblyInstance assembly;
                List<(PlannedChange Change, FabricationPart Part)> members;

                // --- T1: create the assembly ---
                using (var transaction = NewTransaction(doc, transactionName + " (create)", failureCollector))
                {
                    if (transaction.Start() != TransactionStatus.Started)
                        throw new Bridge.BridgeException(ErrorCodes.TransactionFailed, "Could not start the edit transaction.");

                    // Re-resolve members by UniqueId (TOCTOU): ids can be reused after deletes.
                    members = ResolveMembers(doc, plan, report);
                    if (members.Count == 0)
                    {
                        transaction.RollBack();
                        group.RollBack();
                        return Fail(report, "membersResolved",
                            "No member element could be re-resolved — the model changed since the plan was created. Re-propose.");
                    }

                    var memberIds = members.Select(m => m.Part.Id).ToList();
                    if (!AssemblyInstance.AreElementsValidForAssembly(doc, memberIds, ElementId.InvalidElementId))
                    {
                        transaction.RollBack();
                        group.RollBack();
                        return Fail(report, "membersValidForAssembly",
                            "Revit reports the members can no longer form an assembly together. Re-propose.");
                    }

                    try
                    {
                        var namingCategory = spec.NamingCategoryId != 0
                            ? new ElementId(spec.NamingCategoryId)
                            : members[0].Part.Category.Id;
                        assembly = AssemblyInstance.Create(doc, memberIds, namingCategory);
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                    {
                        transaction.RollBack();
                        group.RollBack();
                        return Fail(report, "assemblyCreated", $"Revit refused to create the assembly: {ex.Message}");
                    }

                    if (transaction.Commit() != TransactionStatus.Committed)
                    {
                        group.RollBack();
                        report.RevitWarnings.AddRange(failureCollector.Messages);
                        return Fail(report, "assemblyCreated",
                            "Revit rejected the assembly-creation transaction. The model is unchanged.");
                    }
                    report.Created.Add(new CreatedArtifact
                    {
                        ElementId = assembly.Id.Value,
                        Kind = "assembly",
                        Name = spec.SpoolName,
                    });
                }

                // --- T2: name the assembly, stamp SpoolName on members ---
                using (var transaction = NewTransaction(doc, transactionName + " (name)", failureCollector))
                {
                    if (transaction.Start() != TransactionStatus.Started)
                    {
                        group.RollBack();
                        return Fail(report, "assemblyNamed", "The naming transaction could not start.");
                    }

                    try
                    {
                        assembly.AssemblyTypeName = spec.SpoolName;
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                    {
                        transaction.RollBack();
                        group.RollBack();
                        return Fail(report, "assemblyNamed",
                            $"The assembly could not be renamed to '{spec.SpoolName}': {ex.Message}");
                    }

                    // Per-part best effort — a part that refuses the stamp stays an assembly
                    // member and is reported as failed, it does not sink the package.
                    foreach (var (change, part) in members)
                    {
                        try
                        {
                            if (spec.SetSpoolNameOnParts) part.SpoolName = spec.SpoolName;
                            report.Succeeded.Add(new ChangeOutcome
                            {
                                ElementId = change.ElementId,
                                FieldName = change.FieldName,
                                OldValue = change.OldValue,
                                NewValue = change.NewValue,
                            });
                        }
                        catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                        {
                            report.Failed.Add(new ChangeOutcome
                            {
                                ElementId = change.ElementId,
                                FieldName = change.FieldName,
                                OldValue = change.OldValue,
                                NewValue = change.NewValue,
                                ErrorCode = ErrorCodes.TransactionFailed,
                                ErrorMessage = $"SpoolName could not be set: {ex.Message}",
                            });
                        }
                    }

                    if (transaction.Commit() != TransactionStatus.Committed)
                    {
                        group.RollBack();
                        report.RevitWarnings.AddRange(failureCollector.Messages);
                        report.Succeeded.Clear();
                        return Fail(report, "assemblyNamed",
                            "Revit rejected the naming transaction. The model is unchanged.");
                    }
                }

                // --- T3: views, schedule, sheet — each artifact best-effort ---
                using (var transaction = NewTransaction(doc, transactionName + " (views)", failureCollector))
                {
                    if (transaction.Start() != TransactionStatus.Started)
                    {
                        group.RollBack();
                        report.Succeeded.Clear();
                        return Fail(report, "artifactsCreated", "The view-creation transaction could not start.");
                    }

                    if (assembly.AllowsAssemblyViewCreation())
                    {
                        var views = CreateViews(doc, assembly, spec, report);
                        var schedule = CreateSchedule(doc, assembly, spec, report);
                        CreateAndPopulateSheet(doc, assembly, spec, views, schedule, report);
                    }
                    else
                    {
                        report.RevitWarnings.Add(
                            "WARNING: Revit reports this assembly does not allow view creation — " +
                            "no views, schedule or sheet were created. The assembly and spool names still stand.");
                    }

                    if (transaction.Commit() != TransactionStatus.Committed)
                    {
                        group.RollBack();
                        report.RevitWarnings.AddRange(failureCollector.Messages);
                        report.Succeeded.Clear();
                        return Fail(report, "artifactsCreated",
                            "Revit rejected the view/sheet-creation transaction. The model is unchanged.");
                    }
                }
                report.RevitWarnings.AddRange(failureCollector.Messages);

                // 5. Post-commit verification: prove the created elements exist and members belong.
                Validate(doc, spec, members.Select(m => m.Change).ToList(), report);

                if (!report.Validation.Passed)
                {
                    group.RollBack();
                    report.RolledBack = true;
                    report.Succeeded.Clear();
                    report.Created.Clear();
                    return report;
                }

                group.Assimilate(); // one Revit Undo entry for the whole package
                return report;
            }
            catch
            {
                if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
                throw;
            }
        }

        private static Transaction NewTransaction(Document doc, string name, CollectingFailuresPreprocessor collector)
        {
            var transaction = new Transaction(doc, name);
            var options = transaction.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(collector);
            options.SetClearAfterRollback(true);
            transaction.SetFailureHandlingOptions(options);
            return transaction;
        }

        private static List<(PlannedChange, FabricationPart)> ResolveMembers(
            Document doc, OperationPlan plan, ExecutionReport report)
        {
            var members = new List<(PlannedChange, FabricationPart)>();
            foreach (var change in plan.Changes)
            {
                void Fail(string code, string message) => report.Failed.Add(new ChangeOutcome
                {
                    ElementId = change.ElementId,
                    FieldName = change.FieldName,
                    OldValue = change.OldValue,
                    NewValue = change.NewValue,
                    ErrorCode = code,
                    ErrorMessage = message,
                });

                var element = doc.GetElement(change.UniqueId);
                if (element == null || element.Id.Value != change.ElementId)
                {
                    Fail(ErrorCodes.StaleElementId, "The element no longer exists (or its id changed) since the plan was created.");
                    continue;
                }
                if (element is not FabricationPart part)
                {
                    Fail(ErrorCodes.NotAFabricationPart, "The element is no longer a FabricationPart.");
                    continue;
                }
                if (element.AssemblyInstanceId != ElementId.InvalidElementId)
                {
                    Fail(ErrorCodes.AlreadyInAssembly, "The element joined another assembly after the plan was created.");
                    continue;
                }
                if (doc.IsWorkshared
                    && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
                {
                    Fail(ErrorCodes.OwnedByOtherUser, "The element became owned by another user after the plan was created.");
                    continue;
                }
                members.Add((change, part));
            }
            return members;
        }

        private static List<View> CreateViews(
            Document doc, AssemblyInstance assembly, SpoolPackageSpec spec, ExecutionReport report)
        {
            var created = new List<View>();
            for (int i = 0; i < spec.Views.Count; i++)
            {
                var token = spec.Views[i];
                var name = spec.ViewNames[i];
                View view;
                try
                {
                    view = token == "3D"
                        ? AssemblyViewUtils.Create3DOrthographic(doc, assembly.Id)
                        : AssemblyViewUtils.CreateDetailSection(doc, assembly.Id, OrientationFor(token));
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    report.RevitWarnings.Add(
                        $"WARNING: view '{name}' ({token}) could not be created and was skipped: {ex.Message}");
                    continue;
                }
                try { view.Name = name; }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    // The view exists either way — report its real name rather than pretending it failed.
                    report.RevitWarnings.Add(
                        $"WARNING: the {token} view was created but could not be renamed to '{name}' " +
                        $"(kept '{view.Name}'): {ex.Message}");
                }
                created.Add(view);
                report.Created.Add(new CreatedArtifact
                {
                    ElementId = view.Id.Value,
                    Kind = token == "3D" ? "view3d" : "viewSection",
                    Name = view.Name,
                });
            }
            return created;
        }

        private static ViewSchedule? CreateSchedule(
            Document doc, AssemblyInstance assembly, SpoolPackageSpec spec, ExecutionReport report)
        {
            if (!spec.CreatePartListSchedule) return null;
            ViewSchedule schedule;
            try
            {
                schedule = AssemblyViewUtils.CreatePartList(doc, assembly.Id);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                report.RevitWarnings.Add(
                    $"WARNING: part-list schedule '{spec.ScheduleName}' could not be created and was skipped: {ex.Message}");
                return null;
            }
            try { schedule.Name = spec.ScheduleName!; }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                report.RevitWarnings.Add(
                    $"WARNING: the part-list schedule was created but could not be renamed to '{spec.ScheduleName}' " +
                    $"(kept '{schedule.Name}'): {ex.Message}");
            }
            try { ConfigurePartListColumns(doc, schedule, report); }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                report.RevitWarnings.Add(
                    $"WARNING: the part list was created but its columns could not be customized " +
                    $"(the default part list was kept): {ex.Message}");
            }
            report.Created.Add(new CreatedArtifact
            {
                ElementId = schedule.Id.Value,
                Kind = "schedule",
                Name = schedule.Name,
            });
            return schedule;
        }

        /// <summary>
        /// Rebuilds the default part list into the standard spool columns
        /// (PartListColumns.Standard): Item Number, Size, Length, Description, and a
        /// "Fabrication Notes" column backed by the Comments parameter — blank by default
        /// and editable per part in the schedule. One row per physical part (itemized),
        /// sorted by item number. Best-effort: a column whose backing field does not exist
        /// in this fabrication configuration is skipped with a warning; if nothing matches,
        /// the default part list is kept untouched.
        /// </summary>
        private static void ConfigurePartListColumns(Document doc, ViewSchedule schedule, ExecutionReport report)
        {
            var definition = schedule.Definition;

            var existingByName = new Dictionary<string, ScheduleField>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < definition.GetFieldCount(); i++)
            {
                var field = definition.GetField(i);
                var name = field.GetName()?.Trim();
                if (!string.IsNullOrEmpty(name) && !existingByName.ContainsKey(name!))
                    existingByName[name!] = field;
            }
            var schedulableByName = new Dictionary<string, SchedulableField>(StringComparer.OrdinalIgnoreCase);
            foreach (var schedulable in definition.GetSchedulableFields())
            {
                string? name;
                try { name = schedulable.GetName(doc)?.Trim(); }
                catch (Autodesk.Revit.Exceptions.ApplicationException) { continue; }
                if (!string.IsNullOrEmpty(name) && !schedulableByName.ContainsKey(name!))
                    schedulableByName[name!] = schedulable;
            }

            var chosen = new List<(PartListColumn Column, ScheduleField Field)>();
            var missing = new List<string>();
            foreach (var column in PartListColumns.Standard)
            {
                var name = PartListColumns.Match(column, existingByName.Keys.Concat(schedulableByName.Keys));
                ScheduleField? field = null;
                if (name != null && existingByName.TryGetValue(name, out var existing))
                    field = existing;
                else if (name != null && schedulableByName.TryGetValue(name, out var addable))
                {
                    try { field = definition.AddField(addable); }
                    catch (Autodesk.Revit.Exceptions.ApplicationException) { /* reported as missing below */ }
                }
                if (field == null) { missing.Add(column.DisplayName); continue; }
                chosen.Add((column, field));
            }

            if (chosen.Count == 0)
            {
                report.RevitWarnings.Add(
                    "WARNING: none of the standard part-list columns (Item Number, Size, Length, Description, " +
                    "Fabrication Notes) could be resolved in this fabrication configuration — the default part list was kept.");
                return;
            }
            if (missing.Count > 0)
                report.RevitWarnings.Add(
                    $"WARNING: part-list column(s) unavailable in this configuration and skipped: {string.Join(", ", missing)}.");

            foreach (var (column, field) in chosen)
            {
                if (field.IsHidden) field.IsHidden = false;
                if (column.Heading != null) field.ColumnHeading = column.Heading;
                field.SheetColumnWidth = column.SheetWidthFeet;
            }

            // Drop every field we did not pick (walk backwards; removal reindexes) so the
            // sheet shows exactly the standard columns. The keep-set is keyed by field NAME:
            // ScheduleFieldId offers no documented value-equality contract to key on.
            var keepNames = new HashSet<string>(
                chosen.Select(c => c.Field.GetName()?.Trim() ?? ""), StringComparer.OrdinalIgnoreCase);
            for (int i = definition.GetFieldCount() - 1; i >= 0; i--)
            {
                var field = definition.GetField(i);
                if (keepNames.Contains(field.GetName()?.Trim() ?? "")) continue;
                try { definition.RemoveField(field.FieldId); }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    field.IsHidden = true; // a field the schedule refuses to shed — hide it instead
                }
            }

            // SetFieldOrder needs a full permutation of the surviving fields, so any
            // unremovable leftover sorts to the end rather than being omitted.
            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < chosen.Count; i++)
                rank[chosen[i].Field.GetName()?.Trim() ?? ""] = i;
            var order = new List<(ScheduleFieldId Id, int Rank)>();
            for (int i = 0; i < definition.GetFieldCount(); i++)
            {
                var field = definition.GetField(i);
                order.Add((field.FieldId,
                    rank.TryGetValue(field.GetName()?.Trim() ?? "", out var r) ? r : int.MaxValue));
            }
            try { definition.SetFieldOrder(order.OrderBy(o => o.Rank).Select(o => o.Id).ToList()); }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                report.RevitWarnings.Add($"WARNING: part-list columns could not be reordered: {ex.Message}");
            }

            // One row per physical part — notes are written per part and the fabricator
            // checks parts off individually; a grouped/counted list defeats both.
            definition.IsItemized = true;

            var itemField = chosen.FirstOrDefault(c => c.Column.Key == "itemNumber").Field;
            if (itemField != null)
            {
                try
                {
                    definition.SetSortGroupFields(new List<ScheduleSortGroupField>
                    {
                        new ScheduleSortGroupField(itemField.FieldId, ScheduleSortOrder.Ascending),
                    });
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    report.RevitWarnings.Add($"WARNING: the part list could not be sorted by Item Number: {ex.Message}");
                }
            }
        }

        private static void CreateAndPopulateSheet(
            Document doc, AssemblyInstance assembly, SpoolPackageSpec spec,
            List<View> views, ViewSchedule? schedule, ExecutionReport report)
        {
            if (!spec.CreateSheet) return;
            ViewSheet sheet;
            try
            {
                sheet = AssemblyViewUtils.CreateSheet(doc, assembly.Id, new ElementId(spec.TitleBlockTypeId));
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                report.RevitWarnings.Add(
                    $"WARNING: sheet '{spec.SheetNumber}' could not be created and was skipped: {ex.Message}");
                return;
            }
            try
            {
                sheet.SheetNumber = spec.SheetNumber!;
                sheet.Name = spec.SheetName!;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                // The sheet exists either way — report the real number rather than pretending it failed.
                report.RevitWarnings.Add(
                    $"WARNING: the sheet was created but could not be renumbered to '{spec.SheetNumber}' " +
                    $"(kept '{sheet.SheetNumber}'): {ex.Message}");
            }
            report.Created.Add(new CreatedArtifact
            {
                ElementId = sheet.Id.Value,
                Kind = "sheet",
                Name = $"{sheet.SheetNumber} - {sheet.Name}",
            });

            doc.Regenerate();

            // The drawing area comes from the REAL title block bounding box on this sheet —
            // sheet coordinates are family-dependent (the block often extends into negative
            // space), so fixed coordinates land views outside the border (seen live).
            var area = ComputeDrawingArea(doc, sheet);
            const double gap = 0.06;

            // The schedule goes on first, at a throwaway position, purely to MEASURE it:
            // its real footprint (column widths x row count) decides the whole layout, and
            // that is only knowable from the placed instance's bounding box.
            ScheduleSheetInstance? scheduleInstance = null;
            double scheduleWidth = 0.0, scheduleHeight = 0.0;
            if (schedule != null)
            {
                try
                {
                    scheduleInstance = ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, XYZ.Zero);
                    doc.Regenerate();
                    var box = scheduleInstance.get_BoundingBox(sheet);
                    if (box != null)
                    {
                        scheduleWidth = box.Max.X - box.Min.X;
                        scheduleHeight = box.Max.Y - box.Min.Y;
                    }
                    report.Created.Add(new CreatedArtifact
                    {
                        ElementId = scheduleInstance.Id.Value,
                        Kind = "scheduleInstance",
                        Name = schedule.Name,
                    });
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    scheduleInstance = null;
                    report.RevitWarnings.Add(
                        $"WARNING: schedule '{schedule.Name}' could not be placed on the sheet: {ex.Message}");
                }
            }

            // Preferred layout: the part list is a full-height column pinned to the
            // drawing area's top-right; views fill the remaining region on the left.
            // When the list is too wide to leave the views usable room, fall back to
            // views-on-top / schedule-below.
            bool sideColumn = scheduleInstance != null
                              && scheduleWidth > 0
                              && scheduleWidth <= area.Width * 0.55;
            var viewArea = sideColumn
                ? new DrawingArea(area.MinX, area.MinY, area.MaxX - scheduleWidth - 2 * gap, area.MaxY)
                : area;
            double viewHeightBudget = scheduleInstance == null || sideColumn ? 0.95 : 0.60;

            ApplyBestViewScale(doc, views, viewArea, viewHeightBudget, report);

            double cursorX = viewArea.MinX, rowTop = viewArea.MaxY, rowMaxHeight = 0.0;
            foreach (var view in views)
            {
                try
                {
                    if (!Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id)) continue;
                    var viewport = Viewport.Create(doc, sheet.Id, view.Id, XYZ.Zero);
                    doc.Regenerate();
                    var (width, height) = ViewportExtent(viewport);

                    if (cursorX > viewArea.MinX + 0.01 && cursorX + width > viewArea.MaxX)
                    {
                        cursorX = viewArea.MinX;
                        rowTop -= rowMaxHeight + gap;
                        rowMaxHeight = 0.0;
                    }
                    viewport.SetBoxCenter(new XYZ(cursorX + width / 2.0, rowTop - height / 2.0, 0));
                    cursorX += width + gap;
                    rowMaxHeight = Math.Max(rowMaxHeight, height);

                    report.Created.Add(new CreatedArtifact
                    {
                        ElementId = viewport.Id.Value,
                        Kind = "viewport",
                        Name = view.Name,
                    });
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    report.RevitWarnings.Add(
                        $"WARNING: view '{view.Name}' could not be placed on the sheet: {ex.Message}");
                }
            }
            double viewsBottom = rowTop - rowMaxHeight;

            if (scheduleInstance != null)
                PositionSchedule(doc, sheet, scheduleInstance, area, sideColumn, viewsBottom, gap,
                    scheduleHeight, report);
        }

        /// <summary>
        /// Moves the placed schedule to its final spot by measuring its bounding box and
        /// translating the instance point — anchor-agnostic, so it holds no matter where
        /// Revit puts the instance origin relative to the drawn table. Side-column mode
        /// pins the table's top-right to the drawing area's top-right; fallback mode puts
        /// it under the views, raised if it would poke below the border (an overlap with
        /// the views is recoverable by hand — a schedule off the sheet, the original bug,
        /// is not visible at all).
        /// </summary>
        private static void PositionSchedule(
            Document doc, ViewSheet sheet, ScheduleSheetInstance instance, DrawingArea area,
            bool sideColumn, double viewsBottom, double gap, double scheduleHeight, ExecutionReport report)
        {
            doc.Regenerate();
            var box = instance.get_BoundingBox(sheet);
            if (box == null) return;

            double targetLeft, targetTop;
            if (sideColumn)
            {
                targetLeft = area.MaxX - (box.Max.X - box.Min.X);
                targetTop = area.MaxY;
            }
            else
            {
                targetLeft = area.MinX;
                var desiredTop = viewsBottom - 2 * gap;
                var lowestTopThatFits = area.MinY + scheduleHeight;
                targetTop = Math.Min(Math.Max(desiredTop, lowestTopThatFits), area.MaxY);
                if (targetTop > desiredTop + 0.001)
                    report.RevitWarnings.Add(
                        "WARNING: the part list is taller than the space under the views — it was raised to " +
                        "stay on the sheet and may overlap the views; rearrange manually or use a larger title block.");
            }

            instance.Point = instance.Point + new XYZ(targetLeft - box.Min.X, targetTop - box.Max.Y, 0);

            if (scheduleHeight > area.Height + 0.001)
                report.RevitWarnings.Add(
                    "WARNING: the part list is taller than the sheet's drawing area — drag its split control " +
                    "in Revit to break it into side-by-side segments, or use a larger title block.");
        }

        private readonly struct DrawingArea
        {
            public DrawingArea(double minX, double minY, double maxX, double maxY)
            { MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY; }
            public double MinX { get; }
            public double MinY { get; }
            public double MaxX { get; }
            public double MaxY { get; }
            public double Width => MaxX - MinX;
            public double Height => MaxY - MinY;
        }

        /// <summary>
        /// Usable layout region inside the title block: block bbox minus a border margin,
        /// with a strip reserved on the right for the block's information panel.
        /// Falls back to a letter-landscape guess when the block cannot be measured.
        /// </summary>
        private static DrawingArea ComputeDrawingArea(Document doc, ViewSheet sheet)
        {
            var titleBlock = new FilteredElementCollector(doc, sheet.Id)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsNotElementType()
                .FirstOrDefault();
            var box = titleBlock?.get_BoundingBox(sheet);
            if (box == null)
                return new DrawingArea(0.25, 0.25, 2.30, 1.90);

            var width = box.Max.X - box.Min.X;
            var height = box.Max.Y - box.Min.Y;
            var margin = Math.Min(width, height) * 0.04;
            // Title blocks keep their revision/identity panel on the right edge; reserve it.
            var infoStrip = Math.Min(Math.Max(width * 0.16, 0.25), 0.60);
            return new DrawingArea(
                box.Min.X + margin,
                box.Min.Y + margin,
                box.Max.X - infoStrip - margin,
                box.Max.Y - margin);
        }

        /// <summary>
        /// Sets one common scale on all views — the largest standard scale (= biggest
        /// drawings) whose row-wrapped layout fits the area width and stays within the
        /// given fraction of the area height (near-full when the schedule sits in its own
        /// side column, ~60% when the schedule must fit below the views).
        /// </summary>
        private static void ApplyBestViewScale(
            Document doc, List<View> views, DrawingArea area, double heightBudget, ExecutionReport report)
        {
            if (views.Count == 0) return;
            doc.Regenerate();

            // Sheet-space size of a view at scale S = crop extent / S, plus label/padding.
            const double padding = 0.14; // viewport padding + view title label allowance
            var extents = new List<(double W, double H)>();
            foreach (var view in views)
            {
                var crop = view.CropBox;
                extents.Add((Math.Abs(crop.Max.X - crop.Min.X), Math.Abs(crop.Max.Y - crop.Min.Y)));
            }

            int[] standardScales = { 8, 12, 16, 24, 32, 48, 64, 96, 128, 192, 256 };
            int chosen = standardScales[standardScales.Length - 1];
            foreach (var scale in standardScales)
            {
                if (FitsAtScale(extents, scale, padding, area, heightBudget)) { chosen = scale; break; }
            }

            foreach (var view in views)
            {
                try { view.Scale = chosen; }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    report.RevitWarnings.Add(
                        $"WARNING: view '{view.Name}' refused scale 1:{chosen}: {ex.Message}");
                }
            }
            doc.Regenerate();
        }

        private static bool FitsAtScale(
            List<(double W, double H)> extents, int scale, double padding, DrawingArea area, double heightBudget)
        {
            const double gap = 0.06;
            double cursorX = 0, totalHeight = 0, rowMaxHeight = 0;
            foreach (var (w, h) in extents)
            {
                var width = w / scale + padding;
                var height = h / scale + padding;
                if (width > area.Width) return false;
                if (cursorX > 0.01 && cursorX + width > area.Width)
                {
                    totalHeight += rowMaxHeight + gap;
                    cursorX = 0;
                    rowMaxHeight = 0;
                }
                cursorX += width + gap;
                rowMaxHeight = Math.Max(rowMaxHeight, height);
            }
            totalHeight += rowMaxHeight;
            return totalHeight <= area.Height * heightBudget;
        }

        /// <summary>Box outline unioned with the view-title label so rows never overlap.</summary>
        private static (double Width, double Height) ViewportExtent(Viewport viewport)
        {
            var box = viewport.GetBoxOutline();
            double minX = box.MinimumPoint.X, minY = box.MinimumPoint.Y;
            double maxX = box.MaximumPoint.X, maxY = box.MaximumPoint.Y;
            try
            {
                var label = viewport.GetLabelOutline();
                minX = Math.Min(minX, label.MinimumPoint.X);
                minY = Math.Min(minY, label.MinimumPoint.Y);
                maxX = Math.Max(maxX, label.MaximumPoint.X);
                maxY = Math.Max(maxY, label.MaximumPoint.Y);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                // No label — the box alone is fine.
            }
            return (maxX - minX, maxY - minY);
        }

        /// <summary>
        /// Post-commit verification. The assembly and member assignment are load-bearing —
        /// their absence fails validation and rolls the group back. Views/schedule/sheet are
        /// artifacts: a missing one was already reported as a warning at creation time.
        /// </summary>
        private static void Validate(
            Document doc, SpoolPackageSpec spec, List<PlannedChange> resolvedChanges, ExecutionReport report)
        {
            var assemblyArtifact = report.Created.FirstOrDefault(c => c.Kind == "assembly");
            var assembly = assemblyArtifact == null ? null : doc.GetElement(new ElementId(assemblyArtifact.ElementId)) as AssemblyInstance;
            var assemblyOk = assembly != null && assembly.AssemblyTypeName == spec.SpoolName;
            report.Validation.Checks.Add(new ValidationCheck
            {
                Name = "assemblyCreated",
                Passed = assemblyOk,
                Detail = assemblyOk
                    ? $"Assembly '{spec.SpoolName}' exists (id {assemblyArtifact!.ElementId})."
                    : "The assembly does not exist after commit.",
            });

            int verifiedMembers = 0;
            var memberProblems = new List<string>();
            if (assembly != null)
            {
                var memberIds = assembly.GetMemberIds().Select(id => id.Value).ToHashSet();
                foreach (var outcome in report.Succeeded)
                {
                    var element = doc.GetElement(new ElementId(outcome.ElementId));
                    var isMember = element != null && memberIds.Contains(outcome.ElementId);
                    var spoolOk = !spec.SetSpoolNameOnParts
                                  || (element is FabricationPart part && part.SpoolName == spec.SpoolName);
                    outcome.ObservedValue = element is FabricationPart p ? p.SpoolName : null;
                    if (isMember && spoolOk) verifiedMembers++;
                    else memberProblems.Add($"element {outcome.ElementId}: member={isMember}, spoolName ok={spoolOk}");
                }
            }
            report.Validation.Checks.Add(new ValidationCheck
            {
                Name = "membersAssigned",
                Passed = memberProblems.Count == 0 && verifiedMembers > 0,
                Detail = memberProblems.Count == 0
                    ? $"{verifiedMembers}/{report.Succeeded.Count} members verified in the assembly."
                    : string.Join("; ", memberProblems.Take(10)),
            });

            int verifiedArtifacts = 0;
            var missingArtifacts = new List<string>();
            foreach (var artifact in report.Created.Where(c => c.Kind != "assembly"))
            {
                if (doc.GetElement(new ElementId(artifact.ElementId)) != null) verifiedArtifacts++;
                else missingArtifacts.Add($"{artifact.Kind} '{artifact.Name}'");
            }
            report.Validation.Checks.Add(new ValidationCheck
            {
                Name = "artifactsCreated",
                Passed = missingArtifacts.Count == 0,
                Detail = missingArtifacts.Count == 0
                    ? $"{verifiedArtifacts} artifact(s) verified (views/schedule/sheet/placements)."
                    : "Vanished after commit: " + string.Join(", ", missingArtifacts),
            });

            var errorFailures = report.RevitWarnings.Any(w => w.StartsWith("ERROR:", StringComparison.Ordinal));
            report.Validation.Checks.Add(new ValidationCheck
            {
                Name = "noErrorSeverityFailures",
                Passed = !errorFailures,
                Detail = errorFailures ? "Revit raised error-severity failures during the transaction." : null,
            });

            report.Validation.Passed =
                assemblyOk
                && memberProblems.Count == 0
                && verifiedMembers > 0
                && missingArtifacts.Count == 0
                && !errorFailures;
        }

        private static AssemblyDetailViewOrientation OrientationFor(string token) => token switch
        {
            "Top" => AssemblyDetailViewOrientation.ElevationTop,
            "Bottom" => AssemblyDetailViewOrientation.ElevationBottom,
            "Left" => AssemblyDetailViewOrientation.ElevationLeft,
            "Right" => AssemblyDetailViewOrientation.ElevationRight,
            "Front" => AssemblyDetailViewOrientation.ElevationFront,
            "Back" => AssemblyDetailViewOrientation.ElevationBack,
            "DetailA" => AssemblyDetailViewOrientation.DetailSectionA,
            "DetailB" => AssemblyDetailViewOrientation.DetailSectionB,
            "HorizontalDetail" => AssemblyDetailViewOrientation.HorizontalDetail,
            _ => throw new ArgumentOutOfRangeException(nameof(token), token, "Unknown view token."),
        };

        private static ExecutionReport Fail(ExecutionReport report, string checkName, string detail)
        {
            report.RolledBack = true;
            report.Succeeded.Clear();
            report.Created.Clear();
            report.RevitWarnings.Add("ERROR: " + detail);
            report.Validation.Passed = false;
            report.Validation.Checks.Add(new ValidationCheck { Name = checkName, Passed = false, Detail = detail });
            return report;
        }
    }
}
