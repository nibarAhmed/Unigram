using System.Linq;
using Telegram.VirtualBuffer.Core;
using Xunit;

namespace Telegram.VirtualBuffer.Tests
{
    public sealed class GroupPresenceTrackerTests
    {
        private const long Family = -1;
        private const long Work = -2;
        private const long Emma = 10;
        private const long Lucas = 11;

        private readonly GroupPresenceTracker _tracker = new();

        private string Members(long chatId, params (long, bool?)[] members)
        {
            return string.Join(' ', _tracker.UpdateMembers(chatId, members).Select(x => Format(x)));
        }

        private string Status(long userId, bool? isOnline)
        {
            return Format(_tracker.UpdateStatus(userId, isOnline));
        }

        private static string Format(PresenceChange? change)
        {
            return change is { } value ? $"{(value.IsOnline ? "+" : "-")}{value.UserId}" : "";
        }

        [Fact]
        public void FirstListIsSilentAndLaterChangesAreReportedOnce()
        {
            Assert.Equal("", Members(Family, (Emma, true), (Lucas, false)));
            Assert.Equal("", Status(Emma, true));
            Assert.Equal("-10", Status(Emma, false));
            Assert.Equal("", Members(Family, (Emma, false), (Lucas, false)));
            Assert.Equal("+10 +11", Members(Family, (Emma, true), (Lucas, true)));
            Assert.Equal("", Status(Lucas, true));
        }

        [Fact]
        public void HidingTheStatusIsNotGoingOffline()
        {
            Members(Family, (Emma, true));
            Assert.Equal("", Status(Emma, null));
            Assert.Equal("", Status(Emma, false));
            Assert.Equal("+10", Status(Emma, true));
        }

        [Fact]
        public void PeopleOutsideTrackedGroupsAreIgnored()
        {
            Assert.Equal("", Status(Emma, true));
            Members(Family, (Emma, true));
            _tracker.RemoveGroup(Family);
            Assert.Equal("", Status(Emma, false));
            Assert.Equal("", Members(Family, (Emma, true)));
        }

        [Fact]
        public void SomeoneInTwoGroupsIsReportedOnceAndSurvivesRemovingOne()
        {
            Members(Family, (Emma, false));
            Members(Work, (Emma, false));
            Assert.Equal("+10", Members(Family, (Emma, true)));
            Assert.Equal("", Members(Work, (Emma, true)));
            _tracker.RemoveGroup(Family);
            Assert.Equal("-10", Status(Emma, false));
        }

        [Fact]
        public void PartialListReportsNewcomersOnlyWhenItReachedPeopleWhoAreNotOnline()
        {
            Members(Family, (Lucas, false));
            Assert.Equal("+10", Members(Family, (Emma, true)));

            Members(Work, (12, true));
            Assert.Equal("", Members(Work, (13, true)));
        }

        [Fact]
        public void SomeoneOnlineWhoDropsOutOfTheListIsKeptUntilOffline()
        {
            Members(Family, (Emma, true), (Lucas, false));
            Members(Family, (Lucas, false));
            Assert.Equal("-10", Status(Emma, false));
            Members(Family, (Lucas, false));
            Assert.Equal("", Status(Emma, true));
            Assert.Equal("+10", Members(Family, (Emma, true)));
        }

        [Fact]
        public void ClearMakesTheNextListSilent()
        {
            Members(Family, (Emma, false));
            _tracker.Clear();
            Assert.Equal("", Members(Family, (Emma, true)));
        }
    }
}
