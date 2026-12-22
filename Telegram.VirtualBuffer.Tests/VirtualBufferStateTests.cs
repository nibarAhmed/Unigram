using System.Collections.Generic;
using Telegram.VirtualBuffer.Core;
using Xunit;

namespace Telegram.VirtualBuffer.Tests
{
    public sealed class VirtualBufferStateTests
    {
        [Fact]
        public void AccountNavigation_RequiresAtLeastTwoSessions_AndStopsAtEnds()
        {
            var state = new VirtualBufferState();
            state.SetActiveSession(1);

            Assert.Equal(VirtualBufferNavStatus.Unavailable, state.StepAccount(new[] { 1 }, 1).Status);

            var sessions = new[] { 1, 2, 3 };
            var next = state.StepAccount(sessions, 1);
            Assert.Equal(VirtualBufferNavStatus.Moved, next.Status);
            Assert.Equal(2, next.Value);
            Assert.Equal(2, state.ActiveSessionId);

            var last = state.StepAccount(sessions, 1);
            Assert.Equal(VirtualBufferNavStatus.Moved, last.Status);
            Assert.Equal(3, last.Value);

            var bottom = state.StepAccount(sessions, 1);
            Assert.Equal(VirtualBufferNavStatus.BoundaryBottom, bottom.Status);
            Assert.Equal(3, bottom.Value);

            var back = state.StepAccount(sessions, -1);
            Assert.Equal(VirtualBufferNavStatus.Moved, back.Status);
            Assert.Equal(2, back.Value);

            state.StepAccount(sessions, -1);
            var top = state.StepAccount(sessions, -1);
            Assert.Equal(VirtualBufferNavStatus.BoundaryTop, top.Status);
            Assert.Equal(1, top.Value);
        }

        [Fact]
        public void ChatNavigation_StopsAtEnds_AndPreservesSelectionPerSession()
        {
            var state = new VirtualBufferState();
            var chatsA = new long[] { 100, 200, 300 };
            var chatsB = new long[] { 900, 901 };

            state.SetActiveSession(1);
            // First step into the chat list always starts at the top (newest) chat, even on PrevChat.
            Assert.Equal(100, state.StepChat(chatsA, -1).Value);
            var middle = state.StepChat(chatsA, 1);
            Assert.Equal(200, middle.Value);
            Assert.False(middle.IsAtEnd(0));
            Assert.False(state.StepChat(chatsA, 1).IsAtEnd(0));
            Assert.True(state.StepChat(chatsA, 1).IsAtEnd(0));

            var top = state.FirstChat(chatsA);
            Assert.Equal(VirtualBufferNavStatus.Moved, top.Status);
            Assert.Equal(100, top.Value);
            Assert.True(top.IsAtEnd(-1));
            Assert.Equal(VirtualBufferNavStatus.BoundaryTop, state.StepChat(chatsA, -1).Status);

            var bottom = state.LastChat(chatsA);
            Assert.Equal(VirtualBufferNavStatus.Moved, bottom.Status);
            Assert.Equal(300, bottom.Value);
            Assert.True(bottom.IsAtEnd(1));
            Assert.Equal(VirtualBufferNavStatus.BoundaryBottom, state.StepChat(chatsA, 1).Status);

            state.SetActiveSession(2);
            Assert.Equal(900, state.StepChat(chatsB, 1).Value);

            state.SetActiveSession(1);
            Assert.Equal(300, state.SelectedChatId);
        }

        [Fact]
        public void MessageNavigation_RequestsOlderHistoryBeforeAnnouncingTop()
        {
            var state = new VirtualBufferState();
            state.SetActiveSession(1);
            var loaded = new long[] { 10, 20 };

            // First step into chat lands on newest message.
            var initial = state.StepMessage(100, loaded, -1, hasMoreOlderHistory: true);
            Assert.Equal(VirtualBufferNavStatus.Moved, initial.Status);
            Assert.Equal(20, initial.Value);
            Assert.False(initial.IsAtEnd(0));

            var prev = state.StepMessage(100, loaded, -1, hasMoreOlderHistory: true);
            Assert.Equal(VirtualBufferNavStatus.Moved, prev.Status);
            Assert.Equal(10, prev.Value);
            Assert.False(prev.IsAtEnd(0));

            // At top of loaded history with more available -> requests GetChatHistory instead of speaking Top.
            var needMore = state.StepMessage(100, loaded, -1, hasMoreOlderHistory: true);
            Assert.Equal(VirtualBufferNavStatus.NeedOlderHistory, needMore.Status);
            Assert.Equal(10, needMore.Value);

            // Once TDLib returns no older messages -> BoundaryTop.
            var atTop = state.StepMessage(100, loaded, -1, hasMoreOlderHistory: false);
            Assert.Equal(VirtualBufferNavStatus.BoundaryTop, atTop.Status);
            Assert.Equal(10, atTop.Value);
            Assert.True(atTop.IsAtEnd(0));
            Assert.False(atTop.IsAtEnd(0, hasMore: true));

            // FirstMessage jumps directly to the oldest loaded message without paging the whole chat.
            var last = state.LastMessage(100, loaded);
            Assert.Equal(VirtualBufferNavStatus.Moved, last.Status);
            Assert.Equal(20, last.Value);

            var firstMoved = state.FirstMessage(100, loaded);
            Assert.Equal(VirtualBufferNavStatus.Moved, firstMoved.Status);
            Assert.Equal(10, firstMoved.Value);

            var firstAtTop = state.FirstMessage(100, loaded);
            Assert.Equal(VirtualBufferNavStatus.BoundaryTop, firstAtTop.Status);
            Assert.Equal(10, firstAtTop.Value);
        }

        [Fact]
        public void IsSelectedChat_OnlyMatchesTheChatOfTheActiveAccount()
        {
            var state = new VirtualBufferState();
            state.SyncSelectedChat(1, 100);
            state.SyncSelectedChat(2, 200);

            Assert.True(state.IsSelectedChat(2, 200));
            Assert.False(state.IsSelectedChat(2, 100));
            Assert.False(state.IsSelectedChat(1, 100));

            state.SetActiveSession(1);
            Assert.True(state.IsSelectedChat(1, 100));
            Assert.False(state.IsSelectedChat(2, 200));

            state.SetActiveSession(3);
            Assert.False(state.IsSelectedChat(3, 0));
        }

        [Fact]
        public void SyncOpenChat_WithoutFocusedMessage_ForgetsCursorOnlyWhenTheChatChanged()
        {
            var state = new VirtualBufferState();
            state.SyncOpenChat(1, 100, 20);

            state.SyncOpenChat(1, 100, 0);
            Assert.Equal(20, state.GetCursorMessageId(100));

            state.SyncOpenChat(1, 200, 0);
            state.SyncOpenChat(1, 100, 0);
            Assert.Equal(0, state.GetCursorMessageId(100));
        }

        [Fact]
        public void LiveAppend_DoesNotMoveCursor_AndDeletionRevalidatesToAdjacent()
        {
            var state = new VirtualBufferState();
            state.SetActiveSession(1);
            state.SyncFocusedMessage(1, 100, 20);

            // New message 30 arrives; cursor stays on 20.
            var afterAppend = new long[] { 10, 20, 30 };
            Assert.Equal(20, state.GetCursorMessageId(100));

            // Deleting current message 20 moves cursor to next newer (30).
            long nextCursor = state.RevalidateCursorAfterDeletion(1, 100, afterAppend, new HashSet<long> { 20 });
            Assert.Equal(30, nextCursor);
            Assert.Equal(30, state.GetCursorMessageId(100));

            // Deleting newest message 30 falls back to older surviving message (10).
            long fallbackCursor = state.RevalidateCursorAfterDeletion(1, 100, new long[] { 10, 30 }, new HashSet<long> { 30 });
            Assert.Equal(10, fallbackCursor);
            Assert.Equal(10, state.GetCursorMessageId(100));

            // Replacing temporary message ID updates cursor in place.
            Assert.True(state.ReplaceCursorMessageId(1, 100, 10, 1000));
            Assert.Equal(1000, state.GetCursorMessageId(100));
            Assert.False(state.ReplaceCursorMessageId(1, 100, 999, 2000));

            // Deleting last remaining message clears cursor.
            long cleared = state.RevalidateCursorAfterDeletion(1, 100, new long[] { 1000 }, new HashSet<long> { 1000 });
            Assert.Equal(0, cleared);
            Assert.Equal(0, state.GetCursorMessageId(100));

            // Deleting all messages in a multi-message list also clears cursor.
            state.SyncFocusedMessage(1, 100, 50);
            long clearedAll = state.RevalidateCursorAfterDeletion(1, 100, new long[] { 40, 50, 60 }, new HashSet<long> { 40, 50, 60 });
            Assert.Equal(0, clearedAll);
            Assert.Equal(0, state.GetCursorMessageId(100));
        }
    }
}
