using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitAgent.Addin.Services
{
    /// <summary>A physical join between two connectors, captured by element + geometric origin (not
    /// connector index — confirmed live that a Specification change can rebuild a part's connector
    /// set, renumbering indices) so it can be broken before a fabrication field change and restored
    /// afterward.</summary>
    public sealed class FabricationConnectorLink
    {
        public long ElementIdA { get; set; }
        public double XA { get; set; }
        public double YA { get; set; }
        public double ZA { get; set; }
        public long ElementIdB { get; set; }
        public double XB { get; set; }
        public double YB { get; set; }
        public double ZB { get; set; }
    }

    /// <summary>One joint that could not be automatically restored after a field change, left disconnected.</summary>
    public sealed class ConnectorReconnectFailure
    {
        public long ElementIdA { get; set; }
        public long ElementIdB { get; set; }
        public string Reason { get; set; } = "";
    }

    public sealed class ReconnectResult
    {
        public int Reconnected { get; set; }
        public List<ConnectorReconnectFailure> Failures { get; } = new List<ConnectorReconnectFailure>();
    }

    /// <summary>
    /// Revit refuses to change FabricationPart.Specification/ServiceId while the part stays
    /// connected to its neighbors ("ERROR: Elements need to be disconnected"), and — confirmed
    /// live 2026-07-15 — it also refuses to Commit a Transaction that disconnects, changes the
    /// field, AND reconnects all in one go: the reconnect has to be committed as its own
    /// Transaction after the disconnect+change Transaction has already committed (matching the
    /// two-step disconnect/edit/reconnect workflow used manually in the Revit UI). This service
    /// finds every connector join touching a set of target elements and breaks/restores them;
    /// the caller (ExecutePlanHandler) runs Disconnect+field-change as Transaction 1 and
    /// Reconnect as Transaction 2, both inside one TransactionGroup.
    ///
    /// Confirmed live 2026-07-15: some parts (round elbows with a calculated bend radius, small
    /// auto-managed coupling/transition fittings, and — per a third confirmed case — apparently
    /// others too) can have Revit delete-and-recreate them, or substantially move their
    /// connectors, as a side effect of a *neighboring* part's field change, not just their own.
    /// This isn't a rare, enumerable edge case — excluding specific elements/families one
    /// Revit-restart at a time doesn't scale. So Reconnect is deliberately best-effort: it
    /// reconnects every joint it can and reports the rest as failures rather than throwing, and
    /// the caller commits the field changes + successful reconnects regardless, surfacing the
    /// failed joints for the user to fix by hand in Revit. Disconnect (Transaction 1, before
    /// anything has changed) has never failed live and stays strict — a disconnect failure there
    /// means the field change literally cannot be applied for that element, so the whole
    /// operation still rolls back in that case.
    /// </summary>
    public static class FabricationConnectorLinkService
    {
        /// <summary>Every connector join touching a target element (target-to-target or target-to-boundary), deduplicated.</summary>
        public static List<FabricationConnectorLink> FindLinks(Document doc, IEnumerable<long> targetElementIds)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var links = new List<FabricationConnectorLink>();

            foreach (var id in targetElementIds)
            {
                if (doc.GetElement(new ElementId(id)) is not FabricationPart part) continue;
                foreach (Connector connector in part.ConnectorManager.Connectors)
                {
                    if (!connector.IsConnected) continue;
                    XYZ originA;
                    try { originA = connector.Origin; }
                    catch (Autodesk.Revit.Exceptions.ApplicationException) { continue; } // non-point connector shape

                    foreach (Connector other in connector.AllRefs)
                    {
                        if (other.Owner == null || other.Owner.Id.Value == part.Id.Value) continue;
                        // AllRefs can include MEPSystem-owned / logical refs; only physical joins
                        // to elements we can re-resolve a ConnectorManager on are break/restorable.
                        if (GetConnectorManager(other.Owner) == null) continue;
                        XYZ originB;
                        try { originB = other.Origin; }
                        catch (Autodesk.Revit.Exceptions.ApplicationException) { continue; }

                        long elA = part.Id.Value, elB = other.Owner.Id.Value;
                        var a = originA;
                        var b = originB;
                        if (elA > elB || (elA == elB && connector.Id > other.Id))
                        {
                            (elA, elB) = (elB, elA);
                            (a, b) = (b, a);
                        }
                        var key = $"{elA}:{a.X:R},{a.Y:R},{a.Z:R}-{elB}:{b.X:R},{b.Y:R},{b.Z:R}";
                        if (!seen.Add(key)) continue;
                        links.Add(new FabricationConnectorLink
                        {
                            ElementIdA = elA, XA = a.X, YA = a.Y, ZA = a.Z,
                            ElementIdB = elB, XB = b.X, YB = b.Y, ZB = b.Z,
                        });
                    }
                }
            }
            return links;
        }

        /// <summary>Breaks every join. Must run inside an open Transaction. Throws if a connector cannot be re-resolved — a disconnect must fully succeed for the field change to be able to commit.</summary>
        public static void Disconnect(Document doc, IReadOnlyList<FabricationConnectorLink> links)
        {
            var (resolved, failed) = ResolveAll(doc, links);
            if (failed.Count > 0)
                throw new InvalidOperationException(
                    $"Could not disconnect {failed.Count} connector join(s): " +
                    string.Join("; ", failed.Select(f => f.Reason)));
            foreach (var (_, a, b) in resolved)
                if (a.IsConnectedTo(b)) a.DisconnectFrom(b);
        }

        /// <summary>Restores every joint it can, inside an open Transaction, after the field change has already committed. Never throws for an individual joint — returns what succeeded and what didn't.</summary>
        public static ReconnectResult Reconnect(Document doc, IReadOnlyList<FabricationConnectorLink> links)
        {
            var (resolved, failed) = ResolveAll(doc, links);
            var result = new ReconnectResult();
            foreach (var f in failed) result.Failures.Add(f);

            foreach (var (link, a, b) in resolved)
            {
                try
                {
                    if (!a.IsConnectedTo(b)) a.ConnectTo(b);
                    result.Reconnected++;
                }
                catch (Exception ex)
                {
                    result.Failures.Add(new ConnectorReconnectFailure
                    {
                        ElementIdA = link.ElementIdA, ElementIdB = link.ElementIdB, Reason = ex.Message,
                    });
                }
            }
            return result;
        }

        /// <summary>Attempts one joint, re-resolving both connectors fresh (a prior rolled-back attempt invalidates cached Connector objects). Must run inside an open Transaction. Returns null on success, else the failure.</summary>
        public static ConnectorReconnectFailure? TryReconnectOne(Document doc, FabricationConnectorLink link)
        {
            var (resolved, failed) = ResolveAll(doc, new[] { link });
            if (failed.Count > 0) return failed[0];
            var (_, a, b) = resolved[0];
            try
            {
                if (!a.IsConnectedTo(b)) a.ConnectTo(b);
                return null;
            }
            catch (Exception ex)
            {
                return new ConnectorReconnectFailure
                {
                    ElementIdA = link.ElementIdA, ElementIdB = link.ElementIdB, Reason = ex.Message,
                };
            }
        }

        /// <summary>
        /// Resolves every link's two connectors where possible. A field change can move a part's
        /// connector positions (e.g. a round elbow's bend radius depends on its Specification) or
        /// even delete/recreate the part entirely, so matching is done per-element: when a part
        /// has N connectors and M recorded joints touching it, the M requests are assigned to N
        /// connectors as a whole (minimizing total squared distance to their pre-change origins)
        /// rather than independently nearest-first — a part with more than one joint could
        /// otherwise have two requests both land on the connector that moved least, silently
        /// wiring the wrong neighbor to the wrong port. An element that no longer resolves, or
        /// resolves with fewer usable connectors than joints touching it, fails only the joints
        /// touching that element — every other link still resolves normally.
        /// </summary>
        private static (List<(FabricationConnectorLink Link, Connector A, Connector B)> Resolved,
                        List<ConnectorReconnectFailure> Failed)
            ResolveAll(Document doc, IReadOnlyList<FabricationConnectorLink> links)
        {
            var requestsByElement = new Dictionary<long, List<(FabricationConnectorLink Link, bool IsSideA)>>();
            foreach (var link in links)
            {
                AddRequest(requestsByElement, link.ElementIdA, link, true);
                AddRequest(requestsByElement, link.ElementIdB, link, false);
            }

            var resolvedConnectors = new Dictionary<(FabricationConnectorLink, bool), Connector>();
            var elementFailureReason = new Dictionary<long, string>();

            foreach (var (elementId, requests) in requestsByElement)
            {
                var element = doc.GetElement(new ElementId(elementId));
                var manager = element == null ? null : GetConnectorManager(element);
                if (manager == null)
                {
                    elementFailureReason[elementId] = $"element {elementId} (or its connector manager) no longer resolves";
                    continue;
                }

                var connectors = new List<Connector>();
                foreach (Connector c in manager.Connectors)
                {
                    try { _ = c.Origin; connectors.Add(c); }
                    catch (Autodesk.Revit.Exceptions.ApplicationException) { /* non-point connector shape */ }
                }
                if (connectors.Count < requests.Count)
                {
                    elementFailureReason[elementId] =
                        $"element {elementId} now has {connectors.Count} usable connector(s) but {requests.Count} recorded joint(s) touch it";
                    continue;
                }

                var assignment = BestAssignment(requests, connectors);
                for (var i = 0; i < requests.Count; i++)
                    resolvedConnectors[(requests[i].Link, requests[i].IsSideA)] = assignment[i];
            }

            var resolved = new List<(FabricationConnectorLink, Connector, Connector)>();
            var failed = new List<ConnectorReconnectFailure>();
            foreach (var link in links)
            {
                var hasA = resolvedConnectors.TryGetValue((link, true), out var a);
                var hasB = resolvedConnectors.TryGetValue((link, false), out var b);
                if (hasA && hasB)
                {
                    resolved.Add((link, a!, b!));
                    continue;
                }
                var reason = !hasA && elementFailureReason.TryGetValue(link.ElementIdA, out var rA) ? rA
                    : !hasB && elementFailureReason.TryGetValue(link.ElementIdB, out var rB) ? rB
                    : "connector could not be resolved";
                failed.Add(new ConnectorReconnectFailure { ElementIdA = link.ElementIdA, ElementIdB = link.ElementIdB, Reason = reason });
            }
            return (resolved, failed);
        }

        private static void AddRequest(
            Dictionary<long, List<(FabricationConnectorLink Link, bool IsSideA)>> byElement,
            long elementId, FabricationConnectorLink link, bool isSideA)
        {
            if (!byElement.TryGetValue(elementId, out var list))
                byElement[elementId] = list = new List<(FabricationConnectorLink, bool)>();
            list.Add((link, isSideA));
        }

        /// <summary>Assigns each request to a distinct connector, minimizing total squared distance to the recorded origin. Fabrication parts have very few connectors, so brute-forcing the permutations is cheap.</summary>
        private static List<Connector> BestAssignment(
            List<(FabricationConnectorLink Link, bool IsSideA)> requests, List<Connector> connectors)
        {
            var targets = requests.Select(r => r.IsSideA
                ? new XYZ(r.Link.XA, r.Link.YA, r.Link.ZA)
                : new XYZ(r.Link.XB, r.Link.YB, r.Link.ZB)).ToList();

            List<int>? bestPerm = null;
            var bestCost = double.MaxValue;
            foreach (var perm in KPermutations(connectors.Count, requests.Count))
            {
                double cost = 0;
                for (var i = 0; i < requests.Count; i++)
                {
                    var o = connectors[perm[i]].Origin;
                    var dx = o.X - targets[i].X;
                    var dy = o.Y - targets[i].Y;
                    var dz = o.Z - targets[i].Z;
                    cost += dx * dx + dy * dy + dz * dz;
                }
                if (cost < bestCost) { bestCost = cost; bestPerm = perm; }
            }
            return bestPerm!.Select(i => connectors[i]).ToList();
        }

        /// <summary>Ordered k-permutations of the indices [0, n).</summary>
        private static IEnumerable<List<int>> KPermutations(int n, int k)
        {
            var indices = Enumerable.Range(0, n).ToList();
            return Permute(indices, k);

            static IEnumerable<List<int>> Permute(List<int> items, int k)
            {
                if (k == 0) { yield return new List<int>(); yield break; }
                for (var i = 0; i < items.Count; i++)
                {
                    var rest = new List<int>(items);
                    rest.RemoveAt(i);
                    foreach (var tail in Permute(rest, k - 1))
                    {
                        var result = new List<int>(k) { items[i] };
                        result.AddRange(tail);
                        yield return result;
                    }
                }
            }
        }

        private static ConnectorManager? GetConnectorManager(Element element) => element switch
        {
            FabricationPart part => part.ConnectorManager,
            MEPCurve curve => curve.ConnectorManager,
            FamilyInstance fi => fi.MEPModel?.ConnectorManager,
            _ => null,
        };
    }
}
