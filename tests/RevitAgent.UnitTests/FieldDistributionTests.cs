using System.Collections.Generic;
using System.Linq;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Dtos;
using RevitAgent.Core.Reporting;
using RevitAgent.Core.Validation;
using Xunit;

namespace RevitAgent.UnitTests
{
    public class DistributionBuilderTests
    {
        [Fact]
        public void Groups_by_display_value_sorted_by_count_with_percentages()
        {
            var builder = new DistributionBuilder(maxSamples: 5);
            for (int i = 0; i < 131; i++) builder.Add(1000 + i, "5", "-2WG [5]");
            for (int i = 0; i < 3; i++) builder.Add(2000 + i, "9", "-4WG [9]");

            var result = builder.Build();

            Assert.Equal(134, result.TotalElementsScanned);
            Assert.Equal(134, result.ElementsWithValue);
            Assert.Equal(0, result.ElementsMissingField);
            Assert.Equal(2, result.DistinctValueCount);

            Assert.Equal("-2WG [5]", result.Groups[0].DisplayValue);
            Assert.Equal(131, result.Groups[0].Count);
            Assert.Equal(97.8, result.Groups[0].Percent);
            Assert.Equal("5", result.Groups[0].Value);

            Assert.Equal("-4WG [9]", result.Groups[1].DisplayValue);
            Assert.Equal(3, result.Groups[1].Count);
            Assert.Equal(2.2, result.Groups[1].Percent);
        }

        [Fact]
        public void Missing_values_are_counted_separately_with_samples()
        {
            var builder = new DistributionBuilder(maxSamples: 2);
            builder.Add(1, "a", "A");
            builder.Add(2, null, null);
            builder.Add(3, null, null);
            builder.Add(4, null, null);

            var result = builder.Build();
            Assert.Equal(4, result.TotalElementsScanned);
            Assert.Equal(1, result.ElementsWithValue);
            Assert.Equal(3, result.ElementsMissingField);
            Assert.Equal(new List<long> { 2, 3 }, result.MissingFieldSampleIds); // capped at maxSamples
        }

        [Fact]
        public void Sample_ids_are_capped_per_group()
        {
            var builder = new DistributionBuilder(maxSamples: 3);
            for (int i = 0; i < 10; i++) builder.Add(i, "x", "X");
            var result = builder.Build();
            Assert.Equal(10, result.Groups[0].Count);
            Assert.Equal(3, result.Groups[0].SampleElementIds.Count);
        }

        [Fact]
        public void Group_count_is_truncated_with_a_note()
        {
            var builder = new DistributionBuilder(maxSamples: 1);
            for (int i = 0; i < DistributionBuilder.MaxGroups + 25; i++)
                builder.Add(i, i.ToString(), "value-" + i);

            var result = builder.Build();
            Assert.True(result.GroupsTruncated);
            Assert.Equal(DistributionBuilder.MaxGroups, result.Groups.Count);
            Assert.Equal(DistributionBuilder.MaxGroups + 25, result.DistinctValueCount);
            Assert.Contains(result.Notes, n => n.Contains("most common"));
        }

        [Fact]
        public void Ties_break_alphabetically_for_stable_output()
        {
            var builder = new DistributionBuilder(maxSamples: 1);
            builder.Add(1, "b", "Beta");
            builder.Add(2, "a", "Alpha");
            var result = builder.Build();
            Assert.Equal(new[] { "Alpha", "Beta" }, result.Groups.Select(g => g.DisplayValue).ToArray());
        }
    }

    public class FieldDistributionValidatorTests
    {
        private static FieldDistributionArgs Valid() => new FieldDistributionArgs
        {
            Field = new DistributionFieldRef { FabricationField = "Specification" },
            Query = new ElementQueryFilter { FabricationOnly = true },
            MaxSampleIds = 5,
        };

        [Fact]
        public void Valid_args_pass()
        {
            Assert.Null(FieldDistributionValidator.Validate(Valid()));
        }

        [Fact]
        public void Exactly_one_field_identifier_is_required()
        {
            var args = Valid();
            args.Field.Name = "Comments"; // two identifiers
            Assert.Equal(ErrorCodes.InvalidInput, FieldDistributionValidator.Validate(args)!.Code);

            args.Field = new DistributionFieldRef(); // zero
            Assert.Equal(ErrorCodes.InvalidInput, FieldDistributionValidator.Validate(args)!.Code);
        }

        [Theory]
        [InlineData("Specification")]
        [InlineData("Service")]
        [InlineData("Material")]
        [InlineData("InsulationSpecification")]
        public void All_four_fabrication_fields_are_accepted(string field)
        {
            var args = Valid();
            args.Field.FabricationField = field;
            Assert.Null(FieldDistributionValidator.Validate(args));
        }

        [Fact]
        public void Unknown_fabrication_field_is_rejected()
        {
            var args = Valid();
            args.Field.FabricationField = "PressureClass";
            Assert.Equal(ErrorCodes.InvalidInput, FieldDistributionValidator.Validate(args)!.Code);
        }

        [Fact]
        public void Query_is_required_and_must_have_criteria()
        {
            var args = Valid();
            args.Query = null;
            Assert.Equal(ErrorCodes.InvalidInput, FieldDistributionValidator.Validate(args)!.Code);

            args.Query = new ElementQueryFilter(); // present but empty
            Assert.Equal(ErrorCodes.InvalidInput, FieldDistributionValidator.Validate(args)!.Code);
        }

        [Fact]
        public void Sample_cap_is_bounded()
        {
            var args = Valid();
            args.MaxSampleIds = 51;
            Assert.Equal(ErrorCodes.InvalidInput, FieldDistributionValidator.Validate(args)!.Code);
            args.MaxSampleIds = -1;
            Assert.Equal(ErrorCodes.InvalidInput, FieldDistributionValidator.Validate(args)!.Code);
            args.MaxSampleIds = 0; // explicit zero (no samples) is allowed
            Assert.Null(FieldDistributionValidator.Validate(args));
        }

        [Fact]
        public void Malformed_shared_parameter_guid_is_rejected()
        {
            var args = Valid();
            args.Field = new DistributionFieldRef { SharedParameterGuid = "nope" };
            Assert.Equal(ErrorCodes.InvalidInput, FieldDistributionValidator.Validate(args)!.Code);
        }
    }
}
