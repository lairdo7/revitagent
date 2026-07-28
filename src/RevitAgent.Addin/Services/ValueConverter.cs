using System;
using System.Globalization;
using Autodesk.Revit.DB;
using RevitAgent.Addin.Bridge;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;

namespace RevitAgent.Addin.Services
{
    /// <summary>
    /// Converts requested values (display units, invariant literals) to Revit internal
    /// values, and applies them to parameters. Kinds:
    ///   string | integer | yesNo | number (document display units, or explicit unitTypeId)
    ///   internalNumber (raw internal double — used only by rollback plans built add-in side).
    /// </summary>
    public static class ValueConverter
    {
        public const string KindString = "string";
        public const string KindInteger = "integer";
        public const string KindNumber = "number";
        public const string KindYesNo = "yesNo";
        public const string KindInternalNumber = "internalNumber";

        /// <summary>
        /// Validates kind-vs-storage compatibility for planning. Returns an error code
        /// (skip reason), or null when the parameter can accept the value.
        /// </summary>
        public static string? CheckCompatibility(Parameter parameter, string kind)
        {
            switch (kind)
            {
                case KindString:
                    return parameter.StorageType == StorageType.String ? null : ErrorCodes.ValueTypeMismatch;
                case KindInteger:
                case KindYesNo:
                    return parameter.StorageType == StorageType.Integer ? null : ErrorCodes.ValueTypeMismatch;
                case KindNumber:
                case KindInternalNumber:
                    return parameter.StorageType == StorageType.Double ? null : ErrorCodes.ValueTypeMismatch;
                default:
                    return ErrorCodes.InvalidInput;
            }
        }

        /// <summary>
        /// Computes the internal raw value (invariant string form) that Apply would
        /// write — used by the planner to detect ALREADY_TARGET_VALUE and by the
        /// validator to verify the post-execution state.
        /// </summary>
        public static string ToInternalRaw(Parameter parameter, string kind, string value, string? unitTypeId)
        {
            switch (kind)
            {
                case KindString:
                    return value;
                case KindInteger:
                    return long.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                case KindYesNo:
                    return value == "true" ? "1" : "0";
                case KindInternalNumber:
                    return double.Parse(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);
                case KindNumber:
                    return ConvertToInternal(parameter, value, unitTypeId).ToString("R", CultureInfo.InvariantCulture);
                default:
                    throw new BridgeException(ErrorCodes.InvalidInput, $"Unknown value kind '{kind}'.");
            }
        }

        /// <summary>
        /// Applies an internal-raw value (as produced by ToInternalRaw and stored in
        /// PlannedChange.NewValue / UndoRecord.OldRawValue) inside an open transaction,
        /// driven by the parameter's storage type. Returns false when Revit refused the set.
        /// </summary>
        public static bool ApplyInternalRaw(Parameter parameter, string raw)
        {
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    return parameter.Set(raw);
                case StorageType.Integer:
                    return parameter.Set((int)long.Parse(raw, CultureInfo.InvariantCulture));
                case StorageType.Double:
                    return parameter.Set(double.Parse(raw, CultureInfo.InvariantCulture));
                default:
                    throw new BridgeException(ErrorCodes.UnsupportedElementType,
                        $"Applying values to {parameter.StorageType} parameters is not supported.");
            }
        }

        private static double ConvertToInternal(Parameter parameter, string value, string? unitTypeId)
        {
            var number = double.Parse(value, CultureInfo.InvariantCulture);
            ForgeTypeId unit;
            if (!string.IsNullOrEmpty(unitTypeId))
            {
                unit = new ForgeTypeId(unitTypeId);
            }
            else
            {
                try
                {
                    unit = parameter.GetUnitTypeId();
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    // Non-measurable double (a ratio/factor): the literal IS the internal value.
                    return number;
                }
            }

            try
            {
                return UnitUtils.ConvertToInternalUnits(number, unit);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                throw new BridgeException(ErrorCodes.UnitParseError,
                    $"Cannot convert {value} using unit '{unit.TypeId}' for this parameter: {ex.Message}",
                    "newValue.unitTypeId");
            }
        }

    }
}
