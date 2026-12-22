//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Telegram.Services.Settings
{
    public partial class NotificationsSettings
    {
        // Replaced as a whole: updates read it on the TDLib thread.
        private volatile HashSet<long> _presenceChats;
        public IReadOnlyCollection<long> PresenceChats => GetPresenceChats();

        public bool IsPresenceAnnounced(long chatId)
        {
            return GetPresenceChats().Contains(chatId);
        }

        public void SetPresenceAnnounced(long chatId, bool value)
        {
            var chats = new HashSet<long>(GetPresenceChats());
            if (value ? chats.Add(chatId) : chats.Remove(chatId))
            {
                _presenceChats = chats;
                AddOrUpdateValue("PresenceChats", string.Join(',', chats.Select(x => x.ToString(CultureInfo.InvariantCulture))));
            }
        }

        private HashSet<long> GetPresenceChats()
        {
            return _presenceChats ??= GetValueOrDefault("PresenceChats", string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => long.Parse(x, CultureInfo.InvariantCulture))
                .ToHashSet();
        }
    }
}
#endif
