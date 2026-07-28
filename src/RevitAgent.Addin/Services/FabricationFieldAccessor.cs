using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitAgent.Addin.Services
{
    /// <summary>
    /// Reads/writes the two FabricationPart properties that are not standard Revit
    /// Parameters (Specification, ServiceId), using the "fab:{FieldName}" stable-id
    /// convention shared with ParameterResolver's "bip:"/"guid:"/"name:" ids.
    /// </summary>
    public static class FabricationFieldAccessor
    {
        public const string Specification = "Specification";
        public const string Service = "Service";

        public static bool IsFabricationStableId(string? stableId) =>
            stableId != null && stableId.StartsWith("fab:", StringComparison.Ordinal);

        public static string StableIdFor(string field) => "fab:" + field;

        public static string FieldFromStableId(string stableId) => stableId.Substring(4);

        /// <summary>Current raw value (the internal integer id) as an invariant string, or null for an unknown field.</summary>
        public static string? ReadRaw(FabricationPart part, string field) => field switch
        {
            Specification => part.Specification.ToString(CultureInfo.InvariantCulture),
            Service => part.ServiceId.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };

        /// <summary>Applies a raw integer id to the given field. Must run inside an open transaction.</summary>
        public static void Apply(FabricationConfiguration config, FabricationPart part, string field, int newId)
        {
            switch (field)
            {
                case Specification:
                    part.Specification = newId;
                    break;
                case Service:
                    if (!config.GetAllLoadedServices().Any(s => s.ServiceId == newId))
                        config.LoadServices(new List<int> { newId });
                    part.ServiceId = newId;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(field), field, "Unknown fabrication field.");
            }
        }

        /// <summary>
        /// Resolves a requested display name to a specification id valid for this specific
        /// part (specifications are scoped per-pattern), matching case-insensitively against
        /// name or abbreviation. Returns null when nothing matches.
        /// </summary>
        public static int? LocateSpecificationByName(FabricationConfiguration config, FabricationPart part, string name)
        {
            foreach (var id in config.GetAllSpecifications(part))
            {
                if (Matches(config.GetSpecificationName(id), name) || Matches(config.GetSpecificationAbbreviation(id), name))
                    return id;
            }
            return null;
        }

        /// <summary>Every specification name valid for this part, for skip-reason messages.</summary>
        public static List<string> AvailableSpecificationNames(FabricationConfiguration config, FabricationPart part) =>
            config.GetAllSpecifications(part)
                .Select(id => config.GetSpecificationName(id))
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!)
                .Distinct()
                .ToList();

        /// <summary>
        /// Resolves a requested display name to a service id defined anywhere in the
        /// document's fabrication configuration (loaded or not), matching case-insensitively
        /// against name or abbreviation. Returns null when nothing matches.
        /// </summary>
        public static int? LocateServiceByName(FabricationConfiguration config, string name)
        {
            foreach (var service in config.GetAllServices())
            {
                if (Matches(service.Name, name) || Matches(service.Abbreviation, name))
                    return service.ServiceId;
            }
            return null;
        }

        /// <summary>Every service name defined in the configuration, for skip-reason messages.</summary>
        public static List<string> AvailableServiceNames(FabricationConfiguration config) =>
            config.GetAllServices().Select(s => s.Name).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();

        private static bool Matches(string? candidate, string requested) =>
            !string.IsNullOrEmpty(candidate) && string.Equals(candidate, requested, StringComparison.OrdinalIgnoreCase);
    }
}
