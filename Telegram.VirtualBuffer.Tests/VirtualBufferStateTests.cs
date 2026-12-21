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
            Assert.Equal(100, state.StepChat(chatsA, 1).Value);
            Assert.Equal(200, state.StepChat(chatsA, 1).Value);

            var top = state.FirstChat(chatsA);
            Assert.Equal(VirtualBufferNavStatus.Moved, top.Status);
            Assert.Equal(100, top.Value);
            Assert.Equal(VirtualBufferNavStatus.BoundaryTop, state.StepChat(chatsA, -1).Status);

            var bottom = state.LastChat(chatsA);
            Assert.Equal(VirtualBufferNavStatus.Moved, bottom.Status);
            Assert.Equal(300, bottom.Value);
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

            var prev = state.StepMessage(100, loaded, -1, hasMoreOlderHistory: true);
            Assert.Equal(VirtualBufferNavStatus.Moved, prev.Status);
            Assert.Equal(10, prev.Value);

            // At top of loaded history with more available -> requests GetChatHistory instead of speaking Top.
            var needMore = state.StepMessage(100, loaded, -1, hasMoreOlderHistory: true);
            Assert.Equal(VirtualBufferNavStatus.NeedOlderHistory, needMore.Status);
            Assert.Equal(10, needMore.Value);

            // Once TDLib returns no older messages -> BoundaryTop.
            var atTop = state.StepMessage(100, loaded, -1, hasMoreOlderHistory: false);
            Assert.Equal(VirtualBufferNavStatus.BoundaryTop, atTop.Status);
            Assert.Equal(10, atTop.Value);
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

            // Deleting last remaining message clears cursor.
            long cleared = state.RevalidateCursorAfterDeletion(1, 100, new long[] { 10 }, new HashSet<long> { 10 });
            Assert.Equal(0, cleared);
            Assert.Equal(0, state.GetCursorMessageId(100));
        }
    }
}
