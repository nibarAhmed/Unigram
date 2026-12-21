using Telegram.VirtualBuffer.Core;
using Xunit;

namespace Telegram.VirtualBuffer.Tests
{
    public class ChatFormatTemplateTests
    {
        private const ChatAnnouncementParts AllParts =
            ChatAnnouncementParts.Type
            | ChatAnnouncementParts.Pinned
            | ChatAnnouncementParts.Unread
            | ChatAnnouncementParts.Mentions
            | ChatAnnouncementParts.Muted
            | ChatAnnouncementParts.Draft
            | ChatAnnouncementParts.LastMessage
            | ChatAnnouncementParts.Time;

        [Theory]
        [InlineData(ChatAnnouncementParts.None, "Team")]
        [InlineData(ChatAnnouncementParts.Default, "Group, Team, 2 new messages, notifications muted")]
        [InlineData(AllParts, "Group, Team, pinned, 2 new messages, 1 mention, notifications muted, Draft: on my way, Bob: check this, 16:43")]
        public void Format_FiltersAndOrdersEnabledParts(ChatAnnouncementParts parts, string expected)
        {
            var fields = new ChatFormatFields
            {
                Type = "Group",
                Title = "Team",
                Pinned = "pinned",
                Unread = "2 new messages",
                Mentions = "1 mention",
                Muted = "notifications muted",
                Draft = "Draft: on my way",
                Last = "Bob: check this",
                Time = "16:43"
            };

            Assert.Equal(expected, ChatFormatTemplate.Format(parts, in fields));
        }

        [Fact]
        public void Format_SkipsMissingValuesForEnabledParts()
        {
            var fields = new ChatFormatFields
            {
                Title = "Alice",
                Time = "12:00"
            };

            var parts = ChatAnnouncementParts.Type
                | ChatAnnouncementParts.LastMessage
                | ChatAnnouncementParts.Time;

            Assert.Equal("Alice, 12:00", ChatFormatTemplate.Format(parts, in fields));
        }
    }
}
