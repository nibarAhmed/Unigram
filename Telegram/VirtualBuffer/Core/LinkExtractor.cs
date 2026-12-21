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
    public enum ExtractedLinkKind
    {
        Url,
        TextUrl,
        Email,
    }

    public readonly record struct RawLinkEntity(ExtractedLinkKind Kind, int Offset, int Length, string ExplicitUrl);

    public readonly record struct ExtractedLink(string DisplayText, string TargetUrl, bool IsEmail);

    public static class LinkExtractor
    {
        public static List<ExtractedLink> Extract(string text, IEnumerable<RawLinkEntity> entities)
        {
            var result = new List<ExtractedLink>();
            if (string.IsNullOrEmpty(text) || entities == null)
            {
                return result;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var entity in entities)
            {
                if (entity.Offset < 0 || entity.Length <= 0 || entity.Offset + entity.Length > text.Length)
                {
                    continue;
                }

                string slice = text.Substring(entity.Offset, entity.Length).Trim();
                string target;
                string display;
                bool isEmail = false;

                switch (entity.Kind)
                {
                    case ExtractedLinkKind.Url:
                        if (string.IsNullOrEmpty(slice))
                        {
                            continue;
                        }
                        target = EnsureScheme(slice);
                        display = slice;
                        break;

                    case ExtractedLinkKind.TextUrl:
                        if (string.IsNullOrWhiteSpace(entity.ExplicitUrl))
                        {
                            continue;
                        }
                        target = EnsureScheme(entity.ExplicitUrl.Trim());
                        display = string.IsNullOrEmpty(slice) ? target : slice;
                        break;

                    case ExtractedLinkKind.Email:
                        if (string.IsNullOrEmpty(slice))
                        {
                            continue;
                        }
                        target = slice.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                            ? slice
                            : "mailto:" + slice;
                        display = slice;
                        isEmail = true;
                        break;

                    default:
                        continue;
                }

                if (seen.Add(target))
                {
                    result.Add(new ExtractedLink(display, target, isEmail));
                }
            }

            return result;
        }

        private static string EnsureScheme(string url)
        {
            if (url.Contains("://", StringComparison.Ordinal) || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                return url;
            }

            return "https://" + url;
        }
    }
}
