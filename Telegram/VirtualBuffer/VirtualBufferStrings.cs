//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
namespace Telegram.VirtualBuffer
{
    internal static class VirtualBufferStrings
    {
        public const string Title = "Virtual buffer";
        public const string SettingsHeader = "Virtual buffer";
        public const string SettingsFooter = "Navigate accounts, chats, and messages with global shortcuts even when Telegram is in the background or closed to the tray.";
        public const string EnableToggle = "Enable virtual buffer";
        public const string ShowNotificationsToggle = "Show Windows notifications while virtual buffer is on";
        public const string SpeechModeLabel = "Background speech mode";
        public const string SpeechModeAll = "All messages";
        public const string SpeechModeMentionsRepliesPrivate = "Mentions, replies and private chats";
        public const string SpeechModeMuted = "Muted";
        public const string SpeakChatActionsToggle = "Speak typing and recording in current chat";
        public const string ChatFormatHeader = "Chat announcement";
        public const string ChatFormatFooter = "Choose what is spoken when switching chats in the virtual buffer. Chat title is always included.";
        public const string UseUnigramChatFormatToggle = "Use Unigram's default chat format";
        public const string ChatPartType = "Chat type (group, channel, bot)";
        public const string ChatPartUnread = "Unread count";
        public const string ChatPartMentions = "Unread mentions";
        public const string ChatPartMuted = "Muted status";
        public const string ChatPartPinned = "Pinned status";
        public const string ChatPartDraft = "Draft message";
        public const string ChatPartLastMessage = "Last message preview";
        public const string ChatPartTime = "Last message time";
        public const string UnreadLabel = "unread";
        public const string ConfigureShortcuts = "Configure virtual buffer shortcuts";

        public const string ShortcutCategory = "Virtual buffer";
        public const string CmdPrevAccount = "Previous account";
        public const string CmdNextAccount = "Next account";
        public const string CmdPrevChat = "Previous chat";
        public const string CmdNextChat = "Next chat";
        public const string CmdFirstChat = "First chat";
        public const string CmdLastChat = "Last chat";
        public const string CmdPrevMessage = "Previous message";
        public const string CmdNextMessage = "Next message";
        public const string CmdFirstMessage = "First message";
        public const string CmdLastMessage = "Last message";
        public const string CmdQuickCompose = "Quick compose";
        public const string CmdQuickReply = "Quick reply";
        public const string CmdOpenLink = "Open link";
        public const string CmdPlayPause = "Play or pause voice message";
        public const string CmdCycleSpeed = "Cycle playback speed";
        public const string CmdRecordPauseResume = "Record, pause or resume voice message";
        public const string CmdSendRecording = "Send voice recording";
        public const string CmdDiscardRecording = "Discard voice recording";
        public const string CmdAcceptCall = "Accept call";
        public const string CmdHangUpCall = "Hang up call";
        public const string CmdMuteCall = "Mute or unmute call";
        public const string CmdShowWindow = "Show or hide Telegram window";
        public const string CmdCycleNotificationMode = "Cycle speech mode";

        public const string TopPrefix = "Top. ";
        public const string BottomPrefix = "Bottom. ";
        public const string NoChats = "No chats";
        public const string NoMessages = "No messages";
        public const string NoChatSelected = "No chat selected";
        public const string NoLinks = "No links";
        public const string OnlyOneAccount = "Only one account signed in";
        public const string MessageNotSent = "Message not sent";
        public const string NothingToPlay = "No voice or audio message selected";
        public const string PlaybackPaused = "Paused";
        public const string PlaybackPlaying = "Playing";
        public const string RecordingStarted = "Recording";
        public const string RecordingFailed = "Could not start recording";
        public const string RecordingPaused = "Recording paused";
        public const string RecordingResumed = "Recording resumed";
        public const string RecordingDiscarded = "Recording discarded";
        public const string RecordingBlockedByCall = "Cannot record during a call";
        public const string NotRecording = "Not recording";
        public const string AccountFallbackFormat = "Account {0}";
        public const string AccountChatsFormat = "{0}{1}, {2} chats{3}";
        public const string PlaybackSpeedFormat = "{0:0.#}x";
        public const string NoActiveCall = "No active call";
        public const string CallAccepted = "Call accepted";
        public const string CallEnded = "Call ended";
        public const string CallMuted = "Call muted";
        public const string CallUnmuted = "Call unmuted";
        public const string QuickComposeTitle = "Quick compose";
        public const string QuickReplyTitle = "Quick reply";
        public const string LinkPickerTitle = "Open link";
        public const string HotkeyConflictPrefix = "Could not register global shortcuts: ";
    }
}
#endif
