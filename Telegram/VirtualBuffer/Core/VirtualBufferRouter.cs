//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

namespace Telegram.VirtualBuffer.Core
{
    public static class VirtualBufferRouter
    {
        public static SpeechRoute RouteSpeech(
            VirtualBufferWindowState windowState,
            bool isHotkeyReply,
            bool focusOnMirroredList)
        {
            if (windowState == VirtualBufferWindowState.Locked)
            {
                return SpeechRoute.Silent;
            }

            if (windowState == VirtualBufferWindowState.Foreground)
            {
                return isHotkeyReply && focusOnMirroredList ? SpeechRoute.Silent : SpeechRoute.Uia;
            }

            return SpeechRoute.Prism;
        }

        public static bool ShouldAnnounceIncoming(
            VirtualBufferSpeechMode mode,
            bool isChatMuted,
            bool isPrivateChat,
            bool isMentionOrReply)
        {
            if (isChatMuted)
            {
                return false;
            }

            return mode switch
            {
                VirtualBufferSpeechMode.All => true,
                VirtualBufferSpeechMode.MentionsRepliesAndPrivate => isPrivateChat || isMentionOrReply,
                VirtualBufferSpeechMode.Muted => false,
                _ => false,
            };
        }

        public static VirtualBufferSpeechMode CycleSpeechMode(VirtualBufferSpeechMode current)
        {
            return current switch
            {
                VirtualBufferSpeechMode.All => VirtualBufferSpeechMode.MentionsRepliesAndPrivate,
                VirtualBufferSpeechMode.MentionsRepliesAndPrivate => VirtualBufferSpeechMode.Muted,
                _ => VirtualBufferSpeechMode.All,
            };
        }

        public static double CyclePlaybackSpeed(double current)
        {
            if (current < 1.25)
            {
                return 1.5;
            }

            if (current < 1.75)
            {
                return 2.0;
            }

            return 1.0;
        }
    }
}
