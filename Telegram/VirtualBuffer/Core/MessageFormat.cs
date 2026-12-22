//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;

namespace Telegram.VirtualBuffer.Core
{
    [Flags]
    public enum MessageAnnouncementParts
    {
        None = 0,
        SentName = 1 << 0,
        ReceivedName = 1 << 1,
        Reactions = 1 << 2,
        LinkDescription = 1 << 3,
        Role = 1 << 4,
        NotSeen = 1 << 5,
        ReplyQuote = 1 << 6,

        SenderName = SentName | ReceivedName,
        Default = SenderName | Reactions | LinkDescription | Role | NotSeen | ReplyQuote
    }
}
