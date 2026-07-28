using System.Collections.Generic;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;
using RevitAgent.Core.Validation;
using Xunit;

namespace RevitAgent.UnitTests
{
    public class ProposalValidatorTests
    {
        private static ProposeParameterChangeArgs Valid() => new ProposeParameterChangeArgs
        {
            Target = new TargetSpec { ElementIds = new List<long> { 42 } },
            Parameter = new ParameterRef { BuiltInParameter = "ALL_MODEL_INSTANCE_COMMENTS" },
            NewValue = new NewValueSpec { Kind = "string", Value = "hello" },
            Description = "test change",
        };

        [Fact]
        public void Valid_args_pass()
        {
            Assert.Null(ProposalValidator.Validate(Valid()));
        }

        [Fact]
        public void Description_is_required_for_the_approver()
        {
            var args = Valid();
            args.Description = " ";
            Assert.Equal(ErrorCodes.InvalidInput, ProposalValidator.Validate(args)!.Code);
        }

        [Fact]
        public void Exactly_one_target_strategy_is_required()
        {
            var args = Valid();
            args.Target.UseCurrentSelection = true; // now two strategies
            Assert.Equal(ErrorCodes.InvalidInput, ProposalValidator.Validate(args)!.Code);

            args.Target = new TargetSpec(); // now zero
            Assert.Equal(ErrorCodes.InvalidInput, ProposalValidator.Validate(args)!.Code);
        }

        [Fact]
        public void Invalid_element_ids_are_rejected()
        {
            var args = Valid();
            args.Target.ElementIds = new List<long> { -5 };
            Assert.Equal(ErrorCodes.InvalidInput, ProposalValidator.Validate(args)!.Code);
        }

        [Fact]
        public void Exactly_one_parameter_identifier_is_required()
        {
            var args = Valid();
            args.Parameter.Name = "Comments"; // two identifiers now
            Assert.Equal(ErrorCodes.InvalidInput, ProposalValidator.Validate(args)!.Code);
        }

        [Fact]
        public void Malformed_shared_parameter_guid_is_rejected()
        {
            var args = Valid();
            args.Parameter = new ParameterRef { SharedParameterGuid = "not-a-guid" };
            Assert.Equal(ErrorCodes.InvalidInput, ProposalValidator.Validate(args)!.Code);
        }

        [Theory]
        [InlineData("integer", "12x")]
        [InlineData("number", "1,5")] // must be invariant culture
        [InlineData("yesNo", "YES")]
        public void Value_literals_must_match_their_kind(string kind, string value)
        {
            var args = Valid();
            args.NewValue = new NewValueSpec { Kind = kind, Value = value };
            Assert.Equal(ErrorCodes.ValueTypeMismatch, ProposalValidator.Validate(args)!.Code);
        }

        [Fact]
        public void Unknown_kind_is_rejected()
        {
            var args = Valid();
            args.NewValue = new NewValueSpec { Kind = "float", Value = "1.5" };
            Assert.Equal(ErrorCodes.InvalidInput, ProposalValidator.Validate(args)!.Code);
        }
    }
}
