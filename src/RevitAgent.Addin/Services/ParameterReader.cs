using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;
using RevitAgent.Contracts.Dtos;

namespace RevitAgent.Addin.Services
{
    /// <summary>Reads every accessible parameter on an element (and its type) into DTOs.</summary>
    public static class ParameterReader
    {
        public static List<ParameterData> ReadAll(Element element, bool asTypeParameters)
        {
            var list = new List<ParameterData>();
            foreach (Parameter parameter in element.Parameters)
            {
                list.Add(Read(parameter, asTypeParameters));
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        public static ParameterData Read(Parameter parameter, bool isTypeParameter)
        {
            var definition = parameter.Definition;
            var data = new ParameterData
            {
                Name = definition?.Name ?? "?",
                StorageType = parameter.StorageType.ToString(),
                IsReadOnly = parameter.IsReadOnly,
                HasValue = parameter.HasValue,
                IsTypeParameter = isTypeParameter,
                IsShared = parameter.IsShared,
            };

            if (parameter.IsShared)
                data.SharedParameterGuid = parameter.GUID.ToString();

            if (definition is InternalDefinition internalDef)
            {
                if (internalDef.BuiltInParameter != BuiltInParameter.INVALID)
                    data.BuiltInParameter = internalDef.BuiltInParameter.ToString();
                var group = internalDef.GetGroupTypeId();
                if (group != null && !string.IsNullOrEmpty(group.TypeId))
                {
                    try { data.GroupName = LabelUtils.GetLabelForGroup(group); }
                    catch (Autodesk.Revit.Exceptions.ApplicationException) { data.GroupName = group.TypeId; }
                }
            }

            if (definition != null)
            {
                var dataType = definition.GetDataType();
                if (dataType != null && !string.IsNullOrEmpty(dataType.TypeId))
                {
                    data.DataTypeId = dataType.TypeId;
                    if (UnitUtils.IsMeasurableSpec(dataType))
                    {
                        try { data.UnitTypeId = parameter.GetUnitTypeId().TypeId; }
                        catch (Autodesk.Revit.Exceptions.ApplicationException) { /* unit not resolvable */ }
                    }
                }
            }

            data.RawValue = ReadRaw(parameter);
            try { data.DisplayValue = parameter.AsValueString(); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { /* some params have no display form */ }

            return data;
        }

        /// <summary>Invariant-culture raw value; the same format the executor writes and validates against.</summary>
        public static string? ReadRaw(Parameter parameter)
        {
            if (!parameter.HasValue) return null;
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    return parameter.AsString();
                case StorageType.Integer:
                    return parameter.AsInteger().ToString(CultureInfo.InvariantCulture);
                case StorageType.Double:
                    return parameter.AsDouble().ToString("R", CultureInfo.InvariantCulture);
                case StorageType.ElementId:
                    return parameter.AsElementId().Value.ToString(CultureInfo.InvariantCulture);
                default:
                    return null;
            }
        }
    }
}
