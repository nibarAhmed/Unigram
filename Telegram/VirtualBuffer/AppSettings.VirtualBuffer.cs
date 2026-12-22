//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using Telegram.Services.Settings;
using Telegram.VirtualBuffer.Core;

namespace Telegram.Services
{
    public static partial class AppSettings
    {
        public static event EventHandler VirtualBufferSettingsChanged;

        private static bool? _virtualBufferEnabled;
        public static bool VirtualBufferEnabled
        {
            get => _virtualBufferEnabled ??= _local.GetValueOrDefault("VirtualBufferEnabled", false);
            set
            {
                if (VirtualBufferEnabled == value)
                {
                    return;
                }

                _local.AddOrUpdateValue(ref _virtualBufferEnabled, "VirtualBufferEnabled", value);
                VirtualBufferSettingsChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        private static bool? _virtualBufferShowToasts;
        public static bool VirtualBufferShowToasts
        {
            get => _virtualBufferShowToasts ??= _local.GetValueOrDefault("VirtualBufferShowToasts", false);
            set
            {
                if (VirtualBufferShowToasts == value)
                {
                    return;
                }

                _local.AddOrUpdateValue(ref _virtualBufferShowToasts, "VirtualBufferShowToasts", value);
                VirtualBufferSettingsChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        private static int? _virtualBufferSpeechMode;
        public static VirtualBufferSpeechMode VirtualBufferSpeechMode
        {
            get => (VirtualBufferSpeechMode)(_virtualBufferSpeechMode ??= _local.GetValueOrDefault("VirtualBufferSpeechMode", (int)VirtualBufferSpeechMode.All));
            set
            {
                if (VirtualBufferSpeechMode == value)
                {
                    return;
                }

                _local.AddOrUpdateValue(ref _virtualBufferSpeechMode, "VirtualBufferSpeechMode", (int)value);
                VirtualBufferSettingsChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        private static bool? _virtualBufferStayOnline;
        public static bool VirtualBufferStayOnline
        {
            get => _virtualBufferStayOnline ??= _local.GetValueOrDefault("VirtualBufferStayOnline", true);
            set
            {
                if (VirtualBufferStayOnline == value)
                {
                    return;
                }

                _local.AddOrUpdateValue(ref _virtualBufferStayOnline, "VirtualBufferStayOnline", value);
                VirtualBufferSettingsChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        private static int? _virtualBufferIdleMinutes;
        public static int VirtualBufferIdleMinutes
        {
            get => _virtualBufferIdleMinutes ??= _local.GetValueOrDefault("VirtualBufferIdleMinutes", 5);
            set
            {
                if (VirtualBufferIdleMinutes == value)
                {
                    return;
                }

                _local.AddOrUpdateValue(ref _virtualBufferIdleMinutes, "VirtualBufferIdleMinutes", value);
                VirtualBufferSettingsChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        private static bool? _virtualBufferUseUnigramChatFormat;
        public static bool VirtualBufferUseUnigramChatFormat
        {
            get => _virtualBufferUseUnigramChatFormat ??= _local.GetValueOrDefault("VirtualBufferUseUnigramChatFormat", false);
            set
            {
                if (VirtualBufferUseUnigramChatFormat == value)
                {
                    return;
                }

                _local.AddOrUpdateValue(ref _virtualBufferUseUnigramChatFormat, "VirtualBufferUseUnigramChatFormat", value);
                VirtualBufferSettingsChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        private static int? _virtualBufferChatFormatParts;
        public static ChatAnnouncementParts VirtualBufferChatFormatParts
        {
            get => (ChatAnnouncementParts)(_virtualBufferChatFormatParts ??= _local.GetValueOrDefault("VirtualBufferChatFormatParts", (int)ChatAnnouncementParts.Default));
            set
            {
                if (VirtualBufferChatFormatParts == value)
                {
                    return;
                }

                _local.AddOrUpdateValue(ref _virtualBufferChatFormatParts, "VirtualBufferChatFormatParts", (int)value);
                VirtualBufferSettingsChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        private static int? _virtualBufferMessageFormatParts;
        public static MessageAnnouncementParts VirtualBufferMessageFormatParts
        {
            get => (MessageAnnouncementParts)(_virtualBufferMessageFormatParts ??= _local.GetValueOrDefault("VirtualBufferMessageFormatParts", (int)MessageAnnouncementParts.Default));
            set
            {
                if (VirtualBufferMessageFormatParts == value)
                {
                    return;
                }

                _local.AddOrUpdateValue(ref _virtualBufferMessageFormatParts, "VirtualBufferMessageFormatParts", (int)value);
                VirtualBufferSettingsChanged?.Invoke(null, EventArgs.Empty);
            }
        }
    }
}
#endif
