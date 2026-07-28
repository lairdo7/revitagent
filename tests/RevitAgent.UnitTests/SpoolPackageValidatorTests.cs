using System.Collections.Generic;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;
using RevitAgent.Core.Validation;
using Xunit;

namespace RevitAgent.UnitTests
{
    public class SpoolPackageValidatorTests
    {
        private static ProposeSpoolPackageArgs ValidArgs() => new ProposeSpoolPackageArgs
        {
            Target = new TargetSpec { ElementIds = new List<long> { 1, 2, 3 } },
            SpoolName = "SPOOL-A-01",
            Description = "Create spool A-01",
        };

        [Fact]
        public void Valid_args_pass()
        {
            Assert.Null(SpoolPackageValidator.Validate(ValidArgs()));
        }

        [Fact]
        public void Null_args_fail()
        {
            var error = SpoolPackageValidator.Validate(null);
            Assert.Equal(ErrorCodes.InvalidInput, error!.Code);
        }

        [Fact]
        public void Description_is_required()
        {
            var args = ValidArgs();
            args.Description = "  ";
            Assert.Equal("description", SpoolPackageValidator.Validate(args)!.Detail);
        }

        [Fact]
        public void Exactly_one_target_strategy_is_required()
        {
            var args = ValidArgs();
            args.Target.UseCurrentSelection = true; // now two strategies
            Assert.Equal("target", SpoolPackageValidator.Validate(args)!.Detail);

            args.Target = new TargetSpec(); // now zero
            Assert.Equal("target", SpoolPackageValidator.Validate(args)!.Detail);
        }

        [Fact]
        public void Non_positive_element_ids_fail()
        {
            var args = ValidArgs();
            args.Target.ElementIds = new List<long> { 5, 0 };
            Assert.Equal("target.elementIds", SpoolPackageValidator.Validate(args)!.Detail);
        }

        [Fact]
        public void Spool_name_is_required()
        {
            var args = ValidArgs();
            args.SpoolName = "";
            Assert.Equal("spoolName", SpoolPackageValidator.Validate(args)!.Detail);
        }

        [Theory]
        [InlineData("bad{name")]
        [InlineData("bad:name")]
        [InlineData("bad\\name")]
        [InlineData("bad?name")]
        [InlineData("bad[name]")]
        public void Spool_name_with_revit_forbidden_characters_fails(string name)
        {
            var args = ValidArgs();
            args.SpoolName = name;
            Assert.Equal("spoolName", SpoolPackageValidator.Validate(args)!.Detail);
        }

        [Fact]
        public void Spool_name_over_100_chars_fails()
        {
            var args = ValidArgs();
            args.SpoolName = new string('x', 101);
            Assert.Equal("spoolName", SpoolPackageValidator.Validate(args)!.Detail);
        }

        [Fact]
        public void Unknown_view_token_fails()
        {
            var args = ValidArgs();
            args.Options.Views = new List<string> { "3D", "Sideways" };
            Assert.Equal("options.views", SpoolPackageValidator.Validate(args)!.Detail);
        }

        [Fact]
        public void Duplicate_view_token_fails_even_with_different_casing()
        {
            var args = ValidArgs();
            args.Options.Views = new List<string> { "front", "Front" };
            Assert.Equal("options.views", SpoolPackageValidator.Validate(args)!.Detail);
        }

        [Fact]
        public void Empty_view_list_fails()
        {
            var args = ValidArgs();
            args.Options.Views = new List<string>();
            Assert.Equal("options.views", SpoolPackageValidator.Validate(args)!.Detail);
        }

        [Fact]
        public void All_documented_view_tokens_are_accepted_case_insensitively()
        {
            var args = ValidArgs();
            args.Options.Views = new List<string>
            {
                "3d", "top", "BOTTOM", "left", "Right", "front", "Back",
                "detaila", "DETAILB", "horizontaldetail",
            };
            Assert.Null(SpoolPackageValidator.Validate(args));
        }

        [Fact]
        public void Normalize_views_returns_canonical_casing()
        {
            var normalized = SpoolPackageValidator.NormalizeViews(new[] { "3d", "FRONT", "detailA" });
            Assert.Equal(new List<string> { "3D", "Front", "DetailA" }, normalized);
        }

        [Fact]
        public void Sheet_number_with_forbidden_characters_fails()
        {
            var args = ValidArgs();
            args.Options.SheetNumber = "SP/01";
            Assert.Equal("options.sheetNumber", SpoolPackageValidator.Validate(args)!.Detail);
        }

        [Fact]
        public void Sanitize_replaces_forbidden_characters_with_dashes()
        {
            Assert.Equal("A-B-C", SpoolPackageValidator.SanitizeForName("A/B:C"));
            Assert.Equal("plain", SpoolPackageValidator.SanitizeForName(" plain "));
        }

        [Fact]
        public void Query_target_is_accepted()
        {
            var args = ValidArgs();
            args.Target = new TargetSpec
            {
                Query = new RevitAgent.Contracts.Dtos.ElementQueryFilter { FabricationOnly = true },
            };
            Assert.Null(SpoolPackageValidator.Validate(args));
        }
    }
}
