using System.Linq;
using RevitAgent.Core.Scheduling;
using Xunit;

namespace RevitAgent.UnitTests
{
    public class PartListColumnsTests
    {
        [Fact]
        public void Standard_HasTheFiveSpoolColumns_InFabricatorOrder()
        {
            var keys = PartListColumns.Standard.Select(c => c.Key).ToArray();
            Assert.Equal(new[] { "itemNumber", "size", "length", "description", "notes" }, keys);
        }

        [Fact]
        public void Standard_NotesColumn_IsBackedByCommentsWithFabricationNotesHeading()
        {
            var notes = PartListColumns.Standard.Single(c => c.Key == "notes");
            Assert.Equal(new[] { "Comments" }, notes.Candidates);
            Assert.Equal("Fabrication Notes", notes.Heading);
            Assert.Equal("Fabrication Notes", notes.DisplayName);
        }

        [Fact]
        public void Standard_EveryColumn_HasAPositiveSheetWidth()
        {
            Assert.All(PartListColumns.Standard, c => Assert.True(c.SheetWidthFeet > 0));
        }

        [Fact]
        public void DisplayName_FallsBackToFirstCandidate_WhenNoHeadingOverride()
        {
            var size = PartListColumns.Standard.Single(c => c.Key == "size");
            Assert.Null(size.Heading);
            Assert.Equal("Size", size.DisplayName);
        }

        [Fact]
        public void Match_PrefersEarlierCandidate_WhenSeveralAreAvailable()
        {
            var size = PartListColumns.Standard.Single(c => c.Key == "size");
            var available = new[] { "Product Size", "Size", "Overall Size" };
            Assert.Equal("Size", PartListColumns.Match(size, available));
        }

        [Fact]
        public void Match_FallsToLaterCandidate_WhenEarlierOnesAreMissing()
        {
            var description = PartListColumns.Standard.Single(c => c.Key == "description");
            var available = new[] { "Family", "Count", "Size" };
            Assert.Equal("Family", PartListColumns.Match(description, available));
        }

        [Fact]
        public void Match_IsCaseInsensitive_AndReturnsTheAvailableSpelling()
        {
            var item = PartListColumns.Standard.Single(c => c.Key == "itemNumber");
            var available = new[] { "ITEM NUMBER" };
            Assert.Equal("ITEM NUMBER", PartListColumns.Match(item, available));
        }

        [Fact]
        public void Match_TrimsWhitespace_OnAvailableNames()
        {
            var length = PartListColumns.Standard.Single(c => c.Key == "length");
            var available = new[] { "  Length  " };
            Assert.Equal("  Length  ", PartListColumns.Match(length, available));
        }

        [Fact]
        public void Match_ReturnsNull_WhenNothingMatches()
        {
            var item = PartListColumns.Standard.Single(c => c.Key == "itemNumber");
            Assert.Null(PartListColumns.Match(item, new[] { "Size", "Length" }));
        }

        [Fact]
        public void Match_IgnoresNullAndEmptyAvailableNames()
        {
            var item = PartListColumns.Standard.Single(c => c.Key == "itemNumber");
            Assert.Null(PartListColumns.Match(item, new[] { null!, "", "   " }));
        }
    }
}
