using System;
using System.Collections.Generic;
using System.Linq;
using RevitAgent.Contracts.Dtos;

namespace RevitAgent.Core.Reporting
{
    /// <summary>
    /// Pure accumulator behind revit_get_field_distribution (Revit-free, unit-tested).
    /// Groups observations by display value — that is what a human means by "the same
    /// value" — keeping the first raw value seen as the group's representative.
    /// </summary>
    public sealed class DistributionBuilder
    {
        /// <summary>Hard cap on returned groups so a pathological field cannot blow up the response.</summary>
        public const int MaxGroups = 200;

        private sealed class Bucket
        {
            public string? RawValue;
            public string Key = "";
            public int Count;
            public readonly List<long> Samples = new List<long>();
        }

        private readonly Dictionary<string, Bucket> _buckets = new Dictionary<string, Bucket>(StringComparer.Ordinal);
        private readonly List<long> _missingSamples = new List<long>();
        private readonly int _maxSamples;
        private int _scanned;
        private int _missing;

        public DistributionBuilder(int maxSamples) =>
            _maxSamples = Math.Max(0, Math.Min(maxSamples, 50));

        /// <summary>Records one element's value; pass null raw AND null display for "field missing / no value".</summary>
        public void Add(long elementId, string? rawValue, string? displayValue)
        {
            _scanned++;
            var key = displayValue ?? rawValue;
            if (key == null)
            {
                _missing++;
                if (_missingSamples.Count < _maxSamples) _missingSamples.Add(elementId);
                return;
            }
            if (!_buckets.TryGetValue(key, out var bucket))
            {
                bucket = new Bucket { Key = key, RawValue = rawValue };
                _buckets[key] = bucket;
            }
            bucket.Count++;
            if (bucket.Samples.Count < _maxSamples) bucket.Samples.Add(elementId);
        }

        public FieldDistributionResult Build()
        {
            var withValue = _scanned - _missing;
            var ordered = _buckets.Values
                .OrderByDescending(b => b.Count)
                .ThenBy(b => b.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var result = new FieldDistributionResult
            {
                TotalElementsScanned = _scanned,
                ElementsWithValue = withValue,
                ElementsMissingField = _missing,
                MissingFieldSampleIds = _missingSamples,
                DistinctValueCount = ordered.Count,
                GroupsTruncated = ordered.Count > MaxGroups,
            };

            foreach (var bucket in ordered.Take(MaxGroups))
            {
                result.Groups.Add(new FieldValueGroup
                {
                    Value = bucket.RawValue,
                    DisplayValue = bucket.Key,
                    Count = bucket.Count,
                    Percent = withValue == 0 ? 0 : Math.Round(bucket.Count * 100.0 / withValue, 1),
                    SampleElementIds = bucket.Samples,
                });
            }
            if (result.GroupsTruncated)
            {
                result.Notes.Add($"{ordered.Count} distinct values found; only the {MaxGroups} most common are returned.");
            }
            return result;
        }
    }
}
