//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using Telegram.Native.Calls;
using Telegram.Services;
using Telegram.Services.Calls;
using Telegram.Td.Api;

namespace Telegram.VirtualBuffer
{
    internal sealed partial class VirtualBufferHost
    {
        private void HandleAcceptCall()
        {
            var activeCall = LifetimeService.Current.Voip.ActiveCall;
            if (activeCall is VoipCall { State: CallStatePending, IsOutgoing: false } call)
            {
                call.Accept(false);
                Speak(Strings.VirtualBufferCallAccepted, isHotkeyReply: true);
            }
            else
            {
                Speak(Strings.VirtualBufferNoActiveCall, isHotkeyReply: true);
            }
        }

        private void HandleHangUpCall()
        {
            var activeCall = LifetimeService.Current.Voip.ActiveCall;
            if (activeCall == null)
            {
                Speak(Strings.VirtualBufferNoActiveCall, isHotkeyReply: true);
                return;
            }

            activeCall.Discard();
            Speak(Strings.VoipCallEnded, isHotkeyReply: true);
        }

        private void HandleMuteCall()
        {
            var activeCall = LifetimeService.Current.Voip.ActiveCall;
            if (activeCall is VoipCall call)
            {
                bool muted = call.AudioState != VoipAudioState.Muted;
                call.AudioState = muted ? VoipAudioState.Muted : VoipAudioState.Active;
                Speak(muted ? Strings.VirtualBufferCallMuted : Strings.VirtualBufferCallUnmuted, isHotkeyReply: true);
            }
            else if (activeCall is VoipGroupCall groupCall)
            {
                bool muted = !groupCall.IsMuted;
                groupCall.IsMuted = muted;
                Speak(muted ? Strings.VirtualBufferCallMuted : Strings.VirtualBufferCallUnmuted, isHotkeyReply: true);
            }
            else
            {
                Speak(Strings.VirtualBufferNoActiveCall, isHotkeyReply: true);
            }
        }
    }
}
#endif
