//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Collections.Generic;
using Telegram.VirtualBuffer;
using Telegram.VirtualBuffer.Core;

namespace Telegram.Services
{
    public partial class ShortcutsService
    {
        public event EventHandler GlobalBindingsChanged;

        private static readonly ShortcutCommand[] _virtualBufferCommands =
        [
            ShortcutCommand.VirtualBufferPrevAccount,
            ShortcutCommand.VirtualBufferNextAccount,
            ShortcutCommand.VirtualBufferPrevChat,
            ShortcutCommand.VirtualBufferNextChat,
            ShortcutCommand.VirtualBufferFirstChat,
            ShortcutCommand.VirtualBufferLastChat,
            ShortcutCommand.VirtualBufferPrevMessage,
            ShortcutCommand.VirtualBufferNextMessage,
            ShortcutCommand.VirtualBufferFirstMessage,
            ShortcutCommand.VirtualBufferLastMessage,
            ShortcutCommand.VirtualBufferQuickCompose,
            ShortcutCommand.VirtualBufferQuickReply,
            ShortcutCommand.VirtualBufferOpenLink,
            ShortcutCommand.VirtualBufferPlayPause,
            ShortcutCommand.VirtualBufferCycleSpeed,
            ShortcutCommand.VirtualBufferRecordPauseResume,
            ShortcutCommand.VirtualBufferSendRecording,
            ShortcutCommand.VirtualBufferDiscardRecording,
            ShortcutCommand.VirtualBufferAcceptCall,
            ShortcutCommand.VirtualBufferHangUpCall,
            ShortcutCommand.VirtualBufferMuteCall,
            ShortcutCommand.VirtualBufferShowWindow,
            ShortcutCommand.VirtualBufferCycleNotificationMode,
        ];

        private void RegisterVirtualBufferCommands()
        {
            _commandByName["vb_prev_account"] = ShortcutCommand.VirtualBufferPrevAccount;
            _commandByName["vb_next_account"] = ShortcutCommand.VirtualBufferNextAccount;
            _commandByName["vb_prev_chat"] = ShortcutCommand.VirtualBufferPrevChat;
            _commandByName["vb_next_chat"] = ShortcutCommand.VirtualBufferNextChat;
            _commandByName["vb_first_chat"] = ShortcutCommand.VirtualBufferFirstChat;
            _commandByName["vb_last_chat"] = ShortcutCommand.VirtualBufferLastChat;
            _commandByName["vb_prev_message"] = ShortcutCommand.VirtualBufferPrevMessage;
            _commandByName["vb_next_message"] = ShortcutCommand.VirtualBufferNextMessage;
            _commandByName["vb_first_message"] = ShortcutCommand.VirtualBufferFirstMessage;
            _commandByName["vb_last_message"] = ShortcutCommand.VirtualBufferLastMessage;
            _commandByName["vb_quick_compose"] = ShortcutCommand.VirtualBufferQuickCompose;
            _commandByName["vb_quick_reply"] = ShortcutCommand.VirtualBufferQuickReply;
            _commandByName["vb_open_link"] = ShortcutCommand.VirtualBufferOpenLink;
            _commandByName["vb_play_pause"] = ShortcutCommand.VirtualBufferPlayPause;
            _commandByName["vb_cycle_speed"] = ShortcutCommand.VirtualBufferCycleSpeed;
            _commandByName["vb_record_pause_resume"] = ShortcutCommand.VirtualBufferRecordPauseResume;
            _commandByName["vb_send_recording"] = ShortcutCommand.VirtualBufferSendRecording;
            _commandByName["vb_discard_recording"] = ShortcutCommand.VirtualBufferDiscardRecording;
            _commandByName["vb_accept_call"] = ShortcutCommand.VirtualBufferAcceptCall;
            _commandByName["vb_hang_up_call"] = ShortcutCommand.VirtualBufferHangUpCall;
            _commandByName["vb_mute_call"] = ShortcutCommand.VirtualBufferMuteCall;
            _commandByName["vb_show_window"] = ShortcutCommand.VirtualBufferShowWindow;
            _commandByName["vb_cycle_notification_mode"] = ShortcutCommand.VirtualBufferCycleNotificationMode;
        }

        public static bool IsGlobalCommand(ShortcutCommand command)
        {
            return command >= ShortcutCommand.VirtualBufferPrevAccount
                && command <= ShortcutCommand.VirtualBufferCycleNotificationMode;
        }

        public static bool AllowsVirtualBufferRepeat(ShortcutCommand command)
        {
            return command is
                ShortcutCommand.VirtualBufferPrevAccount or
                ShortcutCommand.VirtualBufferNextAccount or
                ShortcutCommand.VirtualBufferPrevChat or
                ShortcutCommand.VirtualBufferNextChat or
                ShortcutCommand.VirtualBufferFirstChat or
                ShortcutCommand.VirtualBufferLastChat or
                ShortcutCommand.VirtualBufferPrevMessage or
                ShortcutCommand.VirtualBufferNextMessage or
                ShortcutCommand.VirtualBufferFirstMessage or
                ShortcutCommand.VirtualBufferLastMessage;
        }

        private void AppendVirtualBufferShortcuts(IList<ShortcutList> result)
        {
            if (!AppSettings.VirtualBufferEnabled)
            {
                return;
            }

            var items = new ShortcutList(VirtualBufferStrings.ShortcutCategory);
            foreach (var command in _virtualBufferCommands)
            {
                items.Add(new ShortcutInfo(GetShortcut(command), command));
            }

            result.Add(items);
        }

        public IReadOnlyList<VirtualBufferHotkeySpec> GetVirtualBufferHotkeySpecs()
        {
            var result = new List<VirtualBufferHotkeySpec>();
            foreach (var command in _virtualBufferCommands)
            {
                var shortcut = GetShortcut(command);
                if (shortcut == null)
                {
                    continue;
                }

                uint modifiers = 0;
                if (shortcut.Modifiers.HasFlag(VirtualKeyModifiers.Menu))
                {
                    modifiers |= HotkeyValidation.ModAlt;
                }
                if (shortcut.Modifiers.HasFlag(VirtualKeyModifiers.Control))
                {
                    modifiers |= HotkeyValidation.ModControl;
                }
                if (shortcut.Modifiers.HasFlag(VirtualKeyModifiers.Shift))
                {
                    modifiers |= HotkeyValidation.ModShift;
                }
                if (shortcut.Modifiers.HasFlag(VirtualKeyModifiers.Windows))
                {
                    modifiers |= HotkeyValidation.ModWin;
                }

                result.Add(new VirtualBufferHotkeySpec(
                    (int)command,
                    modifiers,
                    (uint)shortcut.Key,
                    AllowsVirtualBufferRepeat(command),
                    GetLabel(command)));
            }

            return result;
        }

        private void RaiseGlobalBindingsChanged()
        {
            GlobalBindingsChanged?.Invoke(this, EventArgs.Empty);
        }

        private static string GetVirtualBufferLabel(ShortcutCommand command)
        {
            return command switch
            {
                ShortcutCommand.VirtualBufferPrevAccount => VirtualBufferStrings.CmdPrevAccount,
                ShortcutCommand.VirtualBufferNextAccount => VirtualBufferStrings.CmdNextAccount,
                ShortcutCommand.VirtualBufferPrevChat => VirtualBufferStrings.CmdPrevChat,
                ShortcutCommand.VirtualBufferNextChat => VirtualBufferStrings.CmdNextChat,
                ShortcutCommand.VirtualBufferFirstChat => VirtualBufferStrings.CmdFirstChat,
                ShortcutCommand.VirtualBufferLastChat => VirtualBufferStrings.CmdLastChat,
                ShortcutCommand.VirtualBufferPrevMessage => VirtualBufferStrings.CmdPrevMessage,
                ShortcutCommand.VirtualBufferNextMessage => VirtualBufferStrings.CmdNextMessage,
                ShortcutCommand.VirtualBufferFirstMessage => VirtualBufferStrings.CmdFirstMessage,
                ShortcutCommand.VirtualBufferLastMessage => VirtualBufferStrings.CmdLastMessage,
                ShortcutCommand.VirtualBufferQuickCompose => VirtualBufferStrings.CmdQuickCompose,
                ShortcutCommand.VirtualBufferQuickReply => VirtualBufferStrings.CmdQuickReply,
                ShortcutCommand.VirtualBufferOpenLink => VirtualBufferStrings.CmdOpenLink,
                ShortcutCommand.VirtualBufferPlayPause => VirtualBufferStrings.CmdPlayPause,
                ShortcutCommand.VirtualBufferCycleSpeed => VirtualBufferStrings.CmdCycleSpeed,
                ShortcutCommand.VirtualBufferRecordPauseResume => VirtualBufferStrings.CmdRecordPauseResume,
                ShortcutCommand.VirtualBufferSendRecording => VirtualBufferStrings.CmdSendRecording,
                ShortcutCommand.VirtualBufferDiscardRecording => VirtualBufferStrings.CmdDiscardRecording,
                ShortcutCommand.VirtualBufferAcceptCall => VirtualBufferStrings.CmdAcceptCall,
                ShortcutCommand.VirtualBufferHangUpCall => VirtualBufferStrings.CmdHangUpCall,
                ShortcutCommand.VirtualBufferMuteCall => VirtualBufferStrings.CmdMuteCall,
                ShortcutCommand.VirtualBufferShowWindow => VirtualBufferStrings.CmdShowWindow,
                ShortcutCommand.VirtualBufferCycleNotificationMode => VirtualBufferStrings.CmdCycleNotificationMode,
                _ => null
            };
        }
    }
}
#endif
