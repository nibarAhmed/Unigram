//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;

namespace Telegram.VirtualBuffer.Core
{
    [Flags]
    public enum ChatAnnouncementParts
    {
        None = 0,
        Type = 1 << 0,
        Unread = 1 << 1,
        Mentions = 1 << 2,
        Muted = 1 << 3,
        Pinned = 1 << 4,
        Draft = 1 << 5,
        LastMessage = 1 << 6,
        Time = 1 << 7,

        Default = Type | Unread | Muted
    }

    public readonly struct ChatFormatFields
    {
        public string Type { get; init; }
        public string Title { get; init; }
        public string Pinned { get; init; }
        public string Unread { get; init; }
        public string Mentions { get; init; }
        public string Muted { get; init; }
        public string Draft { get; init; }
        public string Last { get; init; }
        public string Time { get; init; }
    }

    public static class ChatFormatTemplate
    {
        public static string Format(ChatAnnouncementParts parts, in ChatFormatFields fields)
        {
            var segments = new List<string>(9);

            if (parts.HasFlag(ChatAnnouncementParts.Type))
            {
                AddIfNotEmpty(segments, fields.Type);
            }

            AddIfNotEmpty(segments, fields.Title);

            if (parts.HasFlag(ChatAnnouncementParts.Pinned))
            {
                AddIfNotEmpty(segments, fields.Pinned);
            }

            if (parts.HasFlag(ChatAnnouncementParts.Unread))
            {
                AddIfNotEmpty(segments, fields.Unread);
            }

            if (parts.HasFlag(ChatAnnouncementParts.Mentions))
            {
                AddIfNotEmpty(segments, fields.Mentions);
            }

            if (parts.HasFlag(ChatAnnouncementParts.Muted))
            {
                AddIfNotEmpty(segments, fields.Muted);
            }

            if (parts.HasFlag(ChatAnnouncementParts.Draft))
            {
                AddIfNotEmpty(segments, fields.Draft);
            }

            if (parts.HasFlag(ChatAnnouncementParts.LastMessage))
            {
                AddIfNotEmpty(segments, fields.Last);
            }

            if (parts.HasFlag(ChatAnnouncementParts.Time))
            {
                AddIfNotEmpty(segments, fields.Time);
            }

            return string.Join(", ", segments);
        }

        private static void AddIfNotEmpty(List<string> segments, string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                segments.Add(value.Trim());
            }
        }
    }
}
