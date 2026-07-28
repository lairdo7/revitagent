using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAgent.Addin.Bridge;
using RevitAgent.Addin.Services;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Planning;

namespace RevitAgent.Addin.Handlers
{
    /// <summary>
    /// revit_execute_approved_plan — the only write path in the MVP.
    /// Preconditions (all enforced here, regardless of what the MCP side claims):
    /// user approval recorded by the pane, permission mode, kill switch (dispatcher),
    /// document identity, plan single-use, element re-validation by UniqueId.
    /// Runs in a TransactionGroup; validation failure rolls the whole group back.
    /// </summary>
    public sealed class ExecutePlanHandler : IBridgeCommandHandler
    {
        private sealed class Args { public string PlanId { get; set; } = ""; }

        public string ToolName => ToolNames.ExecuteApprovedPlan;
        public bool IsWrite => true;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var parsed = context.ParseArgs<Args>(args);
            var uidoc = DocumentInfoBuilder.RequireActiveDocument(app);
            var doc = uidoc.Document;
            var stopwatch = Stopwatch.StartNew();

            // Atomic Approved -> Executing; blocks duplicates, expiry, unapproved plans.
            var blockError = context.Plans.TryBeginExecution(parsed.PlanId, out var stored);
            if (blockError != null || stored == null)
                throw new BridgeException(blockError ?? ErrorCodes.PlanNotFound, DescribeBlock(blockError, parsed.PlanId));

            var plan = stored.Plan;
            context.AuditPlanId = plan.PlanId;
            context.AuditDocumentTitle = doc.Title;
            context.AuditDocumentPathHash = plan.DocumentPathHash;

            try
            {
                if (context.EffectiveMode < plan.RequiredPermission)
                    throw new BridgeException(ErrorCodes.PermissionDenied,
                        $"Plan requires {plan.RequiredPermission}; the effective mode is {context.EffectiveMode}.");

                if (DocumentInfoBuilder.PathHash(doc) != plan.DocumentPathHash)
                    throw new BridgeException(ErrorCodes.DocumentMismatch,
                        $"The active document is not the one the plan was created for ('{plan.DocumentTitle}'). " +
                        "Re-propose against the current document.");

                if (plan.Changes.Count == 0)
                    throw new BridgeException(ErrorCodes.ValidationFailed,
                        "The plan contains no executable changes (everything was skipped at proposal time).");

                var report = RunTransaction(doc, stored, context);
                report.DurationMs = stopwatch.ElapsedMilliseconds;

                var finalState = report.RolledBack ? PlanState.Failed : PlanState.Executed;
                context.Plans.CompleteExecution(plan.PlanId, finalState,
                    report.RolledBack ? null : ExtractUndo(report, stored));
                report.PlanState = finalState;

                // A successful rollback plan retires its original.
                if (!report.RolledBack && stored.RollbackOfPlanId != null)
                    context.Plans.CompleteExecution(stored.RollbackOfPlanId, PlanState.RolledBack, null);

                report.AuditRecordId = context.Audit.Append(new AuditRecord
                {
                    Tool = ToolName,
                    CorrelationId = context.CorrelationId,
                    EventKind = report.RolledBack ? "rolledBack" : "executed",
                    PlanId = plan.PlanId,
                    DocumentTitle = doc.Title,
                    DocumentPathHash = plan.DocumentPathHash,
                    AffectedElementCount = report.Succeeded.Count,
                    ElementIds = report.Succeeded.Select(c => c.ElementId).Take(100).ToList(),
                    PermissionMode = context.EffectiveMode.ToString(),
                    ApprovedBy = plan.ApprovedBy,
                    Result = report.RolledBack ? "rolledBack" : "ok",
                    ErrorCode = report.RolledBack ? ErrorCodes.ValidationFailed : null,
                    DurationMs = report.DurationMs,
                });

                context.AuditElementIds = report.Succeeded.Select(c => c.ElementId).ToList();
                context.AuditElementCount = report.Succeeded.Count;
                return report;
            }
            catch (BridgeException)
            {
                context.Plans.CompleteExecution(plan.PlanId, PlanState.Failed, null);
                throw;
            }
            catch (Exception)
            {
                context.Plans.CompleteExecution(plan.PlanId, PlanState.Failed, null);
                throw;
            }
        }

        private static ExecutionReport RunTransaction(Document doc, StoredPlan stored, CommandContext context)
        {
            var plan = stored.Plan;

            // Spool packages are creation ops with their own transaction/validation shape —
            // the field-change pipeline below (value re-reads, connector disconnect/reconnect,
            // Validate()) does not apply to them.
            if (plan.SpoolPackage != null)
            {
                var spoolReport = SpoolPackageExecutor.Run(doc, stored,
                    $"RevitAgent: {Truncate(plan.Description, 60)} [{plan.CorrelationId}]");
                spoolReport.CorrelationId = context.CorrelationId;
                return spoolReport;
            }

            var report = new ExecutionReport
            {
                PlanId = plan.PlanId,
                CorrelationId = context.CorrelationId,
                TransactionName = $"RevitAgent: {Truncate(plan.Description, 60)} [{plan.CorrelationId}]",
                RollbackAvailable = false,
            };
            var undoCandidates = new List<UndoRecord>();

            using var group = new TransactionGroup(doc, report.TransactionName);
            if (group.Start() != TransactionStatus.Started)
                throw new BridgeException(ErrorCodes.TransactionFailed, "Could not start the transaction group (document busy or read-only).");

            try
            {
                // Revit refuses Specification/ServiceId changes while a FabricationPart stays
                // connected to its neighbors, AND (confirmed live) refuses to Commit a single
                // Transaction that disconnects, changes the field, and reconnects all at once —
                // the reconnect must Commit as its own Transaction after the change has already
                // committed. So: Transaction 1 = disconnect + field changes; Transaction 2 =
                // reconnect. Both live inside the one TransactionGroup below, so a failure in
                // either rolls the whole operation back and leaves the model untouched.
                var fabTargetIds = plan.Changes
                    .Where(c => c.StableFieldId != null && FabricationFieldAccessor.IsFabricationStableId(c.StableFieldId))
                    .Select(c => c.ElementId).Distinct().ToList();
                List<FabricationConnectorLink> links = new List<FabricationConnectorLink>();

                var failureCollector = new CollectingFailuresPreprocessor();
                using (var transaction = new Transaction(doc, report.TransactionName))
                {
                    var options = transaction.GetFailureHandlingOptions();
                    options.SetFailuresPreprocessor(failureCollector);
                    options.SetClearAfterRollback(true);
                    transaction.SetFailureHandlingOptions(options);

                    if (transaction.Start() != TransactionStatus.Started)
                        throw new BridgeException(ErrorCodes.TransactionFailed, "Could not start the edit transaction.");

                    if (fabTargetIds.Count > 0)
                    {
                        doc.Regenerate();
                        links = FabricationConnectorLinkService.FindLinks(doc, fabTargetIds);
                    }

                    string? disconnectFailure = null;
                    if (links.Count > 0)
                    {
                        try { FabricationConnectorLinkService.Disconnect(doc, links); }
                        catch (Exception ex) { disconnectFailure = $"Could not disconnect connectors before the fabrication field change: {ex.Message}"; }
                    }

                    if (disconnectFailure == null)
                    {
                        foreach (var change in plan.Changes)
                        {
                            ApplyChange(doc, change, report, undoCandidates);
                        }
                    }

                    if (disconnectFailure != null)
                    {
                        transaction.RollBack();
                        group.RollBack();
                        return Fail(report, "connectorsDisconnected", disconnectFailure);
                    }

                    if (transaction.Commit() != TransactionStatus.Committed)
                    {
                        group.RollBack();
                        report.RevitWarnings.AddRange(failureCollector.Messages);
                        return Fail(report, "transactionCommitted",
                            "Revit rejected the transaction (an error-severity failure occurred). The model is unchanged.");
                    }
                }
                report.RevitWarnings.AddRange(failureCollector.Messages);

                // Reconnect is deliberately best-effort (see FabricationConnectorLinkService remarks):
                // some parts move or get replaced by Revit as a side effect of a neighbor's field
                // change, not enumerable in advance. A joint that can't be restored is left
                // disconnected and reported — it does not roll back the field changes or the
                // joints that DID reconnect. Fast path is a single batch transaction; if Revit
                // rejects that at commit, each joint retries in its own transaction so one bad
                // joint cannot take the others down with it.
                List<ConnectorReconnectFailure> reconnectFailures = new List<ConnectorReconnectFailure>();
                if (links.Count > 0)
                {
                    var reconnectResult = TryReconnectBatch(doc, report.TransactionName, links, report.RevitWarnings);
                    if (reconnectResult == null)
                    {
                        report.RevitWarnings.Add(
                            "Revit rejected reconnecting all joints in one transaction; retrying each joint individually.");
                        reconnectResult = ReconnectPerJoint(doc, report.TransactionName, links);
                    }
                    reconnectFailures = reconnectResult.Failures;
                    report.ConnectorLinksRestored = reconnectResult.Reconnected;
                    report.ConnectorLinksFailed = reconnectFailures.Count;
                }

                Validate(doc, plan, report);

                if (!report.Validation.Passed)
                {
                    group.RollBack();
                    report.RolledBack = true;
                    report.Succeeded.Clear(); // nothing survived
                    return report;
                }

                if (reconnectFailures.Count > 0)
                {
                    var detail = string.Join("; ", reconnectFailures.Select(f =>
                        $"element {f.ElementIdA} <-> element {f.ElementIdB}: {f.Reason}"));
                    report.Validation.Checks.Add(new ValidationCheck
                    {
                        Name = "connectorsReconnected",
                        Passed = false,
                        Detail = $"{reconnectFailures.Count} joint(s) could not be automatically reconnected and " +
                                 $"are left disconnected — verify and reconnect manually in Revit: {detail}",
                    });
                    report.RevitWarnings.Add(
                        $"WARNING: {reconnectFailures.Count} connector join(s) could not be automatically " +
                        $"reconnected and are left disconnected: {detail}");
                }

                group.Assimilate();
                report.RollbackAvailable = undoCandidates.Count > 0;
                stored.UndoRecords.Clear();
                stored.UndoRecords.AddRange(undoCandidates);
                return report;
            }
            catch
            {
                if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
                throw;
            }
        }

        /// <summary>
        /// Fast-path reconnect: all joints in one Transaction. Returns null when the transaction
        /// cannot start or Revit rejects it at commit — the caller then falls back to per-joint
        /// transactions. Failure-collector messages are deliberately NOT copied into the report on
        /// the rejected path: they carry "ERROR:"-prefixed text that would trip the
        /// noErrorSeverityFailures validation check and roll back the already-committed field
        /// changes, defeating the partial-success policy.
        /// </summary>
        private static ReconnectResult? TryReconnectBatch(
            Document doc, string transactionName, List<FabricationConnectorLink> links, List<string> warnings)
        {
            var collector = new CollectingFailuresPreprocessor();
            using var transaction = new Transaction(doc, transactionName + " (reconnect)");
            var options = transaction.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(collector);
            options.SetClearAfterRollback(true);
            transaction.SetFailureHandlingOptions(options);

            if (transaction.Start() != TransactionStatus.Started) return null;
            var result = FabricationConnectorLinkService.Reconnect(doc, links);
            if (transaction.Commit() != TransactionStatus.Committed) return null;

            warnings.AddRange(collector.Messages);
            return result;
        }

        /// <summary>Robust-path reconnect: one Transaction per joint, so a joint Revit refuses to commit fails alone instead of taking the whole batch down.</summary>
        private static ReconnectResult ReconnectPerJoint(
            Document doc, string transactionName, List<FabricationConnectorLink> links)
        {
            var result = new ReconnectResult();
            foreach (var link in links)
            {
                var collector = new CollectingFailuresPreprocessor();
                using var transaction = new Transaction(doc, transactionName + " (reconnect one)");
                var options = transaction.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(collector);
                options.SetClearAfterRollback(true);
                transaction.SetFailureHandlingOptions(options);

                if (transaction.Start() != TransactionStatus.Started)
                {
                    result.Failures.Add(new ConnectorReconnectFailure
                    {
                        ElementIdA = link.ElementIdA,
                        ElementIdB = link.ElementIdB,
                        Reason = "the reconnect transaction could not start",
                    });
                    continue;
                }

                var failure = FabricationConnectorLinkService.TryReconnectOne(doc, link);
                if (failure == null && transaction.Commit() == TransactionStatus.Committed)
                {
                    result.Reconnected++;
                    continue;
                }

                if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack();
                result.Failures.Add(failure ?? new ConnectorReconnectFailure
                {
                    ElementIdA = link.ElementIdA,
                    ElementIdB = link.ElementIdB,
                    Reason = "Revit rejected the reconnect at commit: " +
                             string.Join("; ", collector.Messages.DefaultIfEmpty("no failure detail")),
                });
            }
            return result;
        }

        /// <summary>Marks the report as a rolled-back failure with one named validation check. The caller has already rolled back the TransactionGroup.</summary>
        private static ExecutionReport Fail(ExecutionReport report, string checkName, string detail)
        {
            report.RolledBack = true;
            report.Succeeded.Clear();
            report.RevitWarnings.Add("ERROR: " + detail);
            report.Validation.Passed = false;
            report.Validation.Checks.Add(new ValidationCheck { Name = checkName, Passed = false, Detail = detail });
            return report;
        }

        private static void ApplyChange(Document doc, PlannedChange change, ExecutionReport report, List<UndoRecord> undo)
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

            // Re-resolve by UniqueId — element ids can be reused after deletes (TOCTOU, threat T12).
            var element = doc.GetElement(change.UniqueId);
            if (element == null || element.Id.Value != change.ElementId)
            {
                Fail(ErrorCodes.StaleElementId, "The element no longer exists (or its id changed) since the plan was created.");
                return;
            }

            if (doc.IsWorkshared
                && WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
            {
                Fail(ErrorCodes.OwnedByOtherUser, "The element became owned by another user after the plan was created.");
                return;
            }

            if (change.StableFieldId != null && FabricationFieldAccessor.IsFabricationStableId(change.StableFieldId))
            {
                ApplyFabricationFieldChange(doc, element, change, report, undo);
                return;
            }

            var parameter = change.StableFieldId == null
                ? null
                : ParameterResolver.ResolveByStableId(element, change.StableFieldId);
            if (parameter == null)
            {
                Fail(ErrorCodes.ParameterNotFound, "The parameter could not be re-resolved on the element.");
                return;
            }

            var currentRaw = ParameterReader.ReadRaw(parameter);
            if (!string.Equals(currentRaw, change.OldValue, StringComparison.Ordinal))
            {
                Fail(ErrorCodes.StaleElementId,
                    $"The value changed since the plan was created (expected '{change.OldValue}', found '{currentRaw}'). Re-propose.");
                return;
            }

            bool accepted;
            try
            {
                accepted = ValueConverter.ApplyInternalRaw(parameter, change.NewValue ?? "");
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                Fail(ErrorCodes.TransactionFailed, $"Revit refused the value: {ex.Message}");
                return;
            }
            if (!accepted)
            {
                Fail(ErrorCodes.TransactionFailed, "Parameter.Set returned false — Revit refused the value.");
                return;
            }

            undo.Add(new UndoRecord
            {
                ElementId = change.ElementId,
                UniqueId = change.UniqueId,
                FieldName = change.FieldName,
                StableFieldId = change.StableFieldId,
                OldRawValue = change.OldValue,
            });
            report.Succeeded.Add(new ChangeOutcome
            {
                ElementId = change.ElementId,
                FieldName = change.FieldName,
                OldValue = change.OldValue,
                NewValue = change.NewValue,
            });
        }

        /// <summary>Applies a change to a non-Parameter FabricationPart field (Specification/ServiceId).</summary>
        private static void ApplyFabricationFieldChange(
            Document doc, Element element, PlannedChange change, ExecutionReport report, List<UndoRecord> undo)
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

            if (element is not FabricationPart part)
            {
                Fail(ErrorCodes.NotAFabricationPart, "The element is no longer a FabricationPart.");
                return;
            }

            var config = FabricationConfiguration.GetFabricationConfiguration(doc);
            if (config == null)
            {
                Fail(ErrorCodes.FabricationConfigMissing, "This document no longer has a loaded fabrication configuration.");
                return;
            }

            var field = FabricationFieldAccessor.FieldFromStableId(change.StableFieldId!);
            var currentRaw = FabricationFieldAccessor.ReadRaw(part, field);
            if (!string.Equals(currentRaw, change.OldValue, StringComparison.Ordinal))
            {
                Fail(ErrorCodes.StaleElementId,
                    $"The value changed since the plan was created (expected '{change.OldValue}', found '{currentRaw}'). Re-propose.");
                return;
            }

            if (!int.TryParse(change.NewValue, out var newId))
            {
                Fail(ErrorCodes.InternalError, $"Plan contains a non-integer target id '{change.NewValue}'.");
                return;
            }

            try
            {
                FabricationFieldAccessor.Apply(config, part, field, newId);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                Fail(ErrorCodes.TransactionFailed, $"Revit refused the value: {ex.Message}");
                return;
            }

            undo.Add(new UndoRecord
            {
                ElementId = change.ElementId,
                UniqueId = change.UniqueId,
                FieldName = change.FieldName,
                StableFieldId = change.StableFieldId,
                OldRawValue = change.OldValue,
            });
            report.Succeeded.Add(new ChangeOutcome
            {
                ElementId = change.ElementId,
                FieldName = change.FieldName,
                OldValue = change.OldValue,
                NewValue = change.NewValue,
            });
        }

        /// <summary>
        /// Post-execution validation: re-read every touched element and prove the change.
        /// A fabrication field change can make Revit delete-and-recreate OTHER parts in the
        /// network as a side effect (confirmed live: small coupling fittings and others) — a
        /// vanished element is therefore NOT a validation failure of the whole operation; it is
        /// moved from Succeeded to Failed (the change was applied, but its element was replaced
        /// and can no longer be verified under its original id) and counted in the report.
        /// </summary>
        private static void Validate(Document doc, OperationPlan plan, ExecutionReport report)
        {
            int verified = 0;
            var mismatches = new List<string>();
            var replaced = new List<ChangeOutcome>();
            foreach (var outcome in report.Succeeded)
            {
                var change = plan.Changes.First(c => c.ElementId == outcome.ElementId && c.FieldName == outcome.FieldName);
                var element = doc.GetElement(change.UniqueId);
                if (element == null)
                {
                    outcome.ErrorCode = ErrorCodes.StaleElementId;
                    outcome.ErrorMessage =
                        "The element was deleted and recreated by Revit as a side effect of the operation; " +
                        "the change cannot be verified on the replacement.";
                    replaced.Add(outcome);
                    continue;
                }
                string? observed;
                if (change.StableFieldId != null && FabricationFieldAccessor.IsFabricationStableId(change.StableFieldId))
                {
                    var field = FabricationFieldAccessor.FieldFromStableId(change.StableFieldId);
                    observed = element is FabricationPart part ? FabricationFieldAccessor.ReadRaw(part, field) : null;
                }
                else
                {
                    var parameter = change.StableFieldId == null
                        ? null
                        : ParameterResolver.ResolveByStableId(element, change.StableFieldId);
                    observed = parameter == null ? null : ParameterReader.ReadRaw(parameter);
                }
                outcome.ObservedValue = observed;
                if (string.Equals(observed, change.NewValue, StringComparison.Ordinal)) verified++;
                else mismatches.Add($"element {change.ElementId}: expected '{change.NewValue}', observed '{observed}'");
            }
            foreach (var outcome in replaced)
            {
                report.Succeeded.Remove(outcome);
                report.Failed.Add(outcome);
            }
            if (replaced.Count > 0)
                report.RevitWarnings.Add(
                    $"WARNING: {replaced.Count} element(s) were deleted and recreated by Revit during the operation " +
                    $"(ids: {string.Join(", ", replaced.Select(r => r.ElementId))}) — their replacements exist in the " +
                    "model but could not be verified or reconnected automatically; check them in Revit.");

            report.Validation.Checks.Add(new ValidationCheck
            {
                Name = "allTargetsApplied",
                Passed = mismatches.Count == 0,
                Detail = mismatches.Count == 0
                    ? $"{verified}/{report.Succeeded.Count} changes re-read and verified."
                    : string.Join("; ", mismatches.Take(10)),
            });
            report.Validation.Checks.Add(new ValidationCheck
            {
                Name = "elementCountsConsistent",
                Passed = report.Succeeded.Count + report.Failed.Count == plan.Changes.Count,
                Detail = $"{report.Succeeded.Count} succeeded + {report.Failed.Count} failed of {plan.Changes.Count} planned.",
            });
            var errorFailures = report.RevitWarnings.Any(w => w.StartsWith("ERROR:", StringComparison.Ordinal));
            report.Validation.Checks.Add(new ValidationCheck
            {
                Name = "noErrorSeverityFailures",
                Passed = !errorFailures,
                Detail = errorFailures ? "Revit raised error-severity failures during the transaction." : null,
            });

            // Policy: partial failure is reported, not rolled back — unless NOTHING succeeded
            // or an applied change did not verify.
            report.Validation.Passed =
                report.Validation.Checks[0].Passed
                && report.Validation.Checks[2].Passed
                && report.Succeeded.Count > 0;
        }

        // Defensive copy: PlanStore.CompleteExecution clears-then-refills stored.UndoRecords,
        // so handing it the SAME list reference would erase the records it is about to copy
        // (this exact aliasing broke rollback for every plan until 2026-07-16).
        private static IEnumerable<UndoRecord> ExtractUndo(ExecutionReport report, StoredPlan stored) =>
            stored.UndoRecords.ToList();

        private static string DescribeBlock(string? code, string planId) => code switch
        {
            ErrorCodes.PlanNotFound => $"No plan '{planId}' exists in this Revit session.",
            ErrorCodes.PlanNotApproved =>
                "The plan has not been approved. Ask the user to click Approve in the Revit Agent pane, " +
                "then call revit_get_plan to confirm the state is 'Approved' before executing.",
            ErrorCodes.PlanExpired => "The plan expired before approval/execution. Propose it again.",
            ErrorCodes.PlanAlreadyExecuted => "This plan was already executed (or is executing). Plans are single-use.",
            _ => $"The plan cannot be executed ({code}).",
        };

        private static string Truncate(string text, int max) =>
            text.Length <= max ? text : text.Substring(0, max - 1) + "…";
    }

    /// <summary>
    /// Collects Revit failures during the transaction. Warnings are recorded and
    /// dismissed (they are all surfaced in the report — never silently); error-severity
    /// failures are recorded and cause a rollback.
    /// </summary>
    internal sealed class CollectingFailuresPreprocessor : IFailuresPreprocessor
    {
        public List<string> Messages { get; } = new List<string>();

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            foreach (var failure in accessor.GetFailureMessages())
            {
                var text = failure.GetDescriptionText();
                if (failure.GetSeverity() == FailureSeverity.Warning)
                {
                    Messages.Add(text);
                    accessor.DeleteWarning(failure);
                }
                else
                {
                    Messages.Add("ERROR: " + text);
                    return FailureProcessingResult.ProceedWithRollBack;
                }
            }
            return FailureProcessingResult.Continue;
        }
    }
}
