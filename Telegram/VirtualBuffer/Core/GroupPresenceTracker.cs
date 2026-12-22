//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using System.Linq;

namespace Telegram.VirtualBuffer.Core
{
    public readonly record struct PresenceChange(long UserId, bool IsOnline);

    /// <summary>Finds who came online or went offline among the members of the tracked groups.</summary>
    public sealed class GroupPresenceTracker
    {
        private sealed record Group(HashSet<long> Members, bool ListsEveryoneOnline);

        private readonly Dictionary<long, Group> _groups = new();
        private readonly HashSet<long> _online = new();

        /// <param name="isOnline">Null when the user hides it.</param>
        public PresenceChange? UpdateStatus(long userId, bool? isOnline)
        {
            if (!_groups.Values.Any(x => x.Members.Contains(userId)))
            {
                return null;
            }

            if (isOnline == true)
            {
                return _online.Add(userId) ? new PresenceChange(userId, true) : null;
            }

            return _online.Remove(userId) && isOnline == false ? new PresenceChange(userId, false) : null;
        }

        /// <param name="members">The whole group, or for a large one the most recently active members.</param>
        public List<PresenceChange> UpdateMembers(long chatId, IReadOnlyCollection<(long UserId, bool? IsOnline)> members)
        {
            var changes = new List<PresenceChange>();
            bool isTracked = _groups.TryGetValue(chatId, out var previous);
            var current = members.Select(x => x.UserId).ToHashSet();

            if (isTracked)
            {
                // Someone who dropped out of a partial list is kept until they go offline.
                current.UnionWith(previous.Members.Where(_online.Contains));
            }

            _groups[chatId] = new Group(current, members.Any(x => x.IsOnline != true));

            foreach (var (userId, isOnline) in members)
            {
                bool wasKnown = isTracked && (previous.ListsEveryoneOnline || previous.Members.Contains(userId));

                if (UpdateStatus(userId, isOnline) is PresenceChange change && (wasKnown || !change.IsOnline))
                {
                    changes.Add(change);
                }
            }

            ForgetUntrackedUsers();
            return changes;
        }

        public bool IsMember(long chatId, long userId)
        {
            return _groups.TryGetValue(chatId, out var group) && group.Members.Contains(userId);
        }

        public void RemoveGroup(long chatId)
        {
            if (_groups.Remove(chatId))
            {
                ForgetUntrackedUsers();
            }
        }

        public void Clear()
        {
            _groups.Clear();
            _online.Clear();
        }

        private void ForgetUntrackedUsers()
        {
            _online.RemoveWhere(userId => !_groups.Values.Any(x => x.Members.Contains(userId)));
        }
    }
}
