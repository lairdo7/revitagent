using System.Collections.Generic;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;
using RevitAgent.Core.Validation;
using Xunit;

namespace RevitAgent.UnitTests
{
    public class FabricationFieldChangeValidatorTests
    {
        private static ProposeFabricationFieldChangeArgs Valid() => new ProposeFabricationFieldChangeArgs
        {
            Target = new TargetSpec { ElementIds = new List<long> { 42 } },
            Field = "Service",
            NewValueName = "-4in WG",
            Description = "pressure class change",
        };

        [Fact]
        public void Valid_args_pass()
        {
            Assert.Null(FabricationFieldChangeValidator.Validate(Valid()));
        }

        [Fact]
        public void Description_is_required_for_the_approver()
        {
            var args = Valid();
            args.Description = " ";
            Assert.Equal(ErrorCodes.InvalidInput, FabricationFieldChangeValidator.Validate(args)!.Code);
        }

        [Fact]
        public void Exactly_one_target_strategy_is_required()
        {
            var args = Valid();
            args.Target.UseCurrentSelection = true; // now two strategies
            Assert.Equal(ErrorCodes.InvalidInput, FabricationFieldChangeValidator.Validate(args)!.Code);

            args.Target = new TargetSpec(); // now zero
            Assert.Equal(ErrorCodes.InvalidInput, FabricationFieldChangeValidator.Validate(args)!.Code);
        }

        [Fact]
        public void Invalid_element_ids_are_rejected()
        {
            var args = Valid();
            args.Target.ElementIds = new List<long> { -5 };
            Assert.Equal(ErrorCodes.InvalidInput, FabricationFieldChangeValidator.Validate(args)!.Code);
        }

        [Theory]
        [InlineData("")]
        [InlineData("Alias")]
        [InlineData("service")] // case-sensitive on purpose — matches the wire enum literal
        public void Field_must_be_specification_or_service(string field)
        {
            var args = Valid();
            args.Field = field;
            Assert.Equal(ErrorCodes.InvalidInput, FabricationFieldChangeValidator.Validate(args)!.Code);
        }

        [Fact]
        public void Specification_field_is_accepted()
        {
            var args = Valid();
            args.Field = "Specification";
            args.NewValueName = "-4WG";
            Assert.Null(FabricationFieldChangeValidator.Validate(args));
        }

        [Fact]
        public void NewValueName_is_required()
        {
            var args = Valid();
            args.NewValueName = " ";
            Assert.Equal(ErrorCodes.InvalidInput, FabricationFieldChangeValidator.Validate(args)!.Code);
        }

        [Fact]
        public void NewValueName_length_is_limited()
        {
            var args = Valid();
            args.NewValueName = new string('x', 257);
            Assert.Equal(ErrorCodes.InvalidInput, FabricationFieldChangeValidator.Validate(args)!.Code);
        }
    }
}
