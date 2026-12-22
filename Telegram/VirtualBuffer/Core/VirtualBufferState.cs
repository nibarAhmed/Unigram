//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Telegram.VirtualBuffer.Core
{
    public sealed class VirtualBufferState
    {
        // Notifications read the selection from TDLib's thread.
        private readonly ConcurrentDictionary<int, long> _selectedChatBySession = new();
        private readonly Dictionary<(int SessionId, long ChatId), long> _cursorMessageByChat = new();

        public int ActiveSessionId { get; private set; }

        public long SelectedChatId
        {
            get => _selectedChatBySession.TryGetValue(ActiveSessionId, out var chatId) ? chatId : 0;
            private set => _selectedChatBySession[ActiveSessionId] = value;
        }

        public bool IsSelectedChat(int sessionId, long chatId)
        {
            return ActiveSessionId == sessionId && _selectedChatBySession.TryGetValue(sessionId, out var selected) && selected == chatId;
        }

        public void SetActiveSession(int sessionId)
        {
            ActiveSessionId = sessionId;
        }

        public long GetCursorMessageId(int sessionId, long chatId)
        {
            return _cursorMessageByChat.TryGetValue((sessionId, chatId), out var messageId) ? messageId : 0;
        }

        public long GetCursorMessageId(long chatId)
        {
            return GetCursorMessageId(ActiveSessionId, chatId);
        }

        public void SyncSelectedChat(int sessionId, long chatId)
        {
            ActiveSessionId = sessionId;
            if (chatId != 0)
            {
                _selectedChatBySession[sessionId] = chatId;
            }
        }

        public void SyncFocusedMessage(int sessionId, long chatId, long messageId)
        {
            ActiveSessionId = sessionId;
            if (chatId != 0)
            {
                _selectedChatBySession[sessionId] = chatId;
                if (messageId != 0)
                {
                    _cursorMessageByChat[(sessionId, chatId)] = messageId;
                }
            }
        }

        // A chat that was just opened without focusing a message starts at its newest one, as in the app.
        public void SyncOpenChat(int sessionId, long chatId, long messageId)
        {
            if (messageId == 0 && (ActiveSessionId != sessionId || SelectedChatId != chatId))
            {
                _cursorMessageByChat.Remove((sessionId, chatId));
            }

            SyncFocusedMessage(sessionId, chatId, messageId);
        }

        public VirtualBufferNavResult<int> StepAccount(IReadOnlyList<int> sessionIds, int delta)
        {
            if (sessionIds == null || sessionIds.Count < 2)
            {
                return new(VirtualBufferNavStatus.Unavailable, ActiveSessionId, -1, sessionIds?.Count ?? 0);
            }

            int index = IndexOf(sessionIds, ActiveSessionId);
            if (index < 0)
            {
                index = 0;
                ActiveSessionId = sessionIds[0];
                return new(VirtualBufferNavStatus.Moved, ActiveSessionId, 0, sessionIds.Count);
            }

            int next = index + delta;
            if (next < 0)
            {
                return new(VirtualBufferNavStatus.BoundaryTop, sessionIds[0], 0, sessionIds.Count);
            }

            if (next >= sessionIds.Count)
            {
                int last = sessionIds.Count - 1;
                return new(VirtualBufferNavStatus.BoundaryBottom, sessionIds[last], last, sessionIds.Count);
            }

            ActiveSessionId = sessionIds[next];
            return new(VirtualBufferNavStatus.Moved, ActiveSessionId, next, sessionIds.Count);
        }

        public VirtualBufferNavResult<long> StepChat(IReadOnlyList<long> chatIds, int delta)
        {
            if (chatIds == null || chatIds.Count == 0)
            {
                return new(VirtualBufferNavStatus.Empty, 0, -1, 0);
            }

            int index = IndexOf(chatIds, SelectedChatId);
            if (index < 0)
            {
                SelectedChatId = chatIds[0];
                return new(VirtualBufferNavStatus.Moved, SelectedChatId, 0, chatIds.Count);
            }

            int next = index + delta;
            if (next < 0)
            {
                SelectedChatId = chatIds[0];
                return new(VirtualBufferNavStatus.BoundaryTop, chatIds[0], 0, chatIds.Count);
            }

            if (next >= chatIds.Count)
            {
                int last = chatIds.Count - 1;
                SelectedChatId = chatIds[last];
                return new(VirtualBufferNavStatus.BoundaryBottom, chatIds[last], last, chatIds.Count);
            }

            SelectedChatId = chatIds[next];
            return new(VirtualBufferNavStatus.Moved, SelectedChatId, next, chatIds.Count);
        }

        public VirtualBufferNavResult<long> FirstChat(IReadOnlyList<long> chatIds)
        {
            if (chatIds == null || chatIds.Count == 0)
            {
                return new(VirtualBufferNavStatus.Empty, 0, -1, 0);
            }

            bool alreadyFirst = SelectedChatId == chatIds[0];
            SelectedChatId = chatIds[0];
            return new(
                alreadyFirst ? VirtualBufferNavStatus.BoundaryTop : VirtualBufferNavStatus.Moved,
                chatIds[0],
                0,
                chatIds.Count);
        }

        public VirtualBufferNavResult<long> LastChat(IReadOnlyList<long> chatIds)
        {
            if (chatIds == null || chatIds.Count == 0)
            {
                return new(VirtualBufferNavStatus.Empty, 0, -1, 0);
            }

            int last = chatIds.Count - 1;
            bool alreadyLast = SelectedChatId == chatIds[last];
            SelectedChatId = chatIds[last];
            return new(
                alreadyLast ? VirtualBufferNavStatus.BoundaryBottom : VirtualBufferNavStatus.Moved,
                chatIds[last],
                last,
                chatIds.Count);
        }

        public VirtualBufferNavResult<long> StepMessage(
            long chatId,
            IReadOnlyList<long> orderedOldestFirst,
            int delta,
            bool hasMoreOlderHistory)
        {
            if (chatId == 0 || orderedOldestFirst == null || orderedOldestFirst.Count == 0)
            {
                return new(VirtualBufferNavStatus.Empty, 0, -1, 0);
            }

            long currentId = GetCursorMessageId(chatId);
            int index = IndexOf(orderedOldestFirst, currentId);

            if (index < 0)
            {
                // First entry into a chat lands on the newest message.
                int newest = orderedOldestFirst.Count - 1;
                long newestId = orderedOldestFirst[newest];
                _cursorMessageByChat[(ActiveSessionId, chatId)] = newestId;
                return new(VirtualBufferNavStatus.Moved, newestId, newest, orderedOldestFirst.Count);
            }

            int next = index + delta;
            if (next < 0)
            {
                if (hasMoreOlderHistory)
                {
                    return new(VirtualBufferNavStatus.NeedOlderHistory, orderedOldestFirst[0], 0, orderedOldestFirst.Count);
                }

                _cursorMessageByChat[(ActiveSessionId, chatId)] = orderedOldestFirst[0];
                return new(VirtualBufferNavStatus.BoundaryTop, orderedOldestFirst[0], 0, orderedOldestFirst.Count);
            }

            if (next >= orderedOldestFirst.Count)
            {
                int last = orderedOldestFirst.Count - 1;
                _cursorMessageByChat[(ActiveSessionId, chatId)] = orderedOldestFirst[last];
                return new(VirtualBufferNavStatus.BoundaryBottom, orderedOldestFirst[last], last, orderedOldestFirst.Count);
            }

            long targetId = orderedOldestFirst[next];
            _cursorMessageByChat[(ActiveSessionId, chatId)] = targetId;
            return new(VirtualBufferNavStatus.Moved, targetId, next, orderedOldestFirst.Count);
        }

        public VirtualBufferNavResult<long> FirstMessage(
            long chatId,
            IReadOnlyList<long> orderedOldestFirst)
        {
            if (chatId == 0 || orderedOldestFirst == null || orderedOldestFirst.Count == 0)
            {
                return new(VirtualBufferNavStatus.Empty, 0, -1, 0);
            }

            long currentId = GetCursorMessageId(chatId);
            bool alreadyFirst = currentId == orderedOldestFirst[0];
            _cursorMessageByChat[(ActiveSessionId, chatId)] = orderedOldestFirst[0];
            return new(
                alreadyFirst ? VirtualBufferNavStatus.BoundaryTop : VirtualBufferNavStatus.Moved,
                orderedOldestFirst[0],
                0,
                orderedOldestFirst.Count);
        }

        public VirtualBufferNavResult<long> LastMessage(long chatId, IReadOnlyList<long> orderedOldestFirst)
        {
            if (chatId == 0 || orderedOldestFirst == null || orderedOldestFirst.Count == 0)
            {
                return new(VirtualBufferNavStatus.Empty, 0, -1, 0);
            }

            int last = orderedOldestFirst.Count - 1;
            long currentId = GetCursorMessageId(chatId);
            bool alreadyLast = currentId == orderedOldestFirst[last];
            _cursorMessageByChat[(ActiveSessionId, chatId)] = orderedOldestFirst[last];
            return new(
                alreadyLast ? VirtualBufferNavStatus.BoundaryBottom : VirtualBufferNavStatus.Moved,
                orderedOldestFirst[last],
                last,
                orderedOldestFirst.Count);
        }

        public bool ReplaceCursorMessageId(int sessionId, long chatId, long oldMessageId, long newMessageId)
        {
            var key = (sessionId, chatId);
            if (_cursorMessageByChat.TryGetValue(key, out long currentId) && currentId == oldMessageId)
            {
                _cursorMessageByChat[key] = newMessageId;
                return true;
            }

            return false;
        }

        public long RevalidateCursorAfterDeletion(
            int sessionId,
            long chatId,
            IReadOnlyList<long> previousOrderedOldestFirst,
            IReadOnlySet<long> deletedMessageIds)
        {
            var key = (sessionId, chatId);
            if (!_cursorMessageByChat.TryGetValue(key, out long currentId) || !deletedMessageIds.Contains(currentId))
            {
                return currentId;
            }

            int oldIndex = IndexOf(previousOrderedOldestFirst, currentId);
            if (oldIndex < 0)
            {
                _cursorMessageByChat.Remove(key);
                return 0;
            }

            // Prefer the next newer surviving message; otherwise fall back to the nearest older one.
            for (int i = oldIndex + 1; i < previousOrderedOldestFirst.Count; i++)
            {
                if (!deletedMessageIds.Contains(previousOrderedOldestFirst[i]))
                {
                    _cursorMessageByChat[key] = previousOrderedOldestFirst[i];
                    return previousOrderedOldestFirst[i];
                }
            }

            for (int i = oldIndex - 1; i >= 0; i--)
            {
                if (!deletedMessageIds.Contains(previousOrderedOldestFirst[i]))
                {
                    _cursorMessageByChat[key] = previousOrderedOldestFirst[i];
                    return previousOrderedOldestFirst[i];
                }
            }

            _cursorMessageByChat.Remove(key);
            return 0;
        }

        private static int IndexOf<T>(IReadOnlyList<T> list, T value)
        {
            var comparer = EqualityComparer<T>.Default;
            for (int i = 0; i < list.Count; i++)
            {
                if (comparer.Equals(list[i], value))
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
