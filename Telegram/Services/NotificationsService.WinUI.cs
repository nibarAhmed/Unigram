//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Td.Api;
using Telegram.VirtualBuffer;

namespace Telegram.Services
{
    public partial class NotificationsService
    {
        public static bool IsShowing(INavigationService navigation, int sessionId, Message message)
        {
            if (navigation?.Session?.Id != sessionId)
            {
                return false;
            }

            var open = navigation.GetChatFromBackStack(currentPageOnly: true);
            return open.ChatId == message.ChatId
                && (open.MessageTopic == null || open.MessageTopic.AreTheSame(message.TopicId));
        }

        // For speech, which can't wait for UpdateNotificationGroup: TDLib holds it back for up to 30
        // seconds while the account is online on another device.
        public bool CanAnnounce(Chat chat, Message message)
        {
            return CanNotify()
                && !IsTooOld(Formatter.ToLocalTime(message.Date))
                && !IsRinging(message)
                && !IsMuted(chat, message);
        }

        public bool IsMuted(Chat chat, Message message)
        {
            return IsMentionNotification(chat, message) ? IsSenderMuted(message.SenderId) : _settings.Notifications.IsMuted(chat);
        }

        public async Task<bool> IsAnnouncementMutedByTopicAsync(Chat chat, Message message)
        {
            if (IsMentionNotification(chat, message))
            {
                return false;
            }

            var muted = IsTopicMutedAsync(chat, message);
            return await Task.WhenAny(muted, Task.Delay(1000)) == muted && await muted;
        }

        public bool IsMentionNotification(Chat chat, Message message)
        {
            if (!message.ContainsUnreadMention)
            {
                return false;
            }

            return chat.NotificationSettings.UseDefaultDisableMentionNotifications && _settings.Notifications.TryGetScope(chat, out var scope)
                ? !scope.DisableMentionNotifications
                : !chat.NotificationSettings.DisableMentionNotifications;
        }

        // TDLib notifies about a mention by the settings of who sent it, not of the chat it is in.
        private bool IsSenderMuted(MessageSender sender)
        {
            if (sender is MessageSenderUser user)
            {
                return _clientService.TryGetChatFromUser(user.UserId, out Chat privateChat)
                    ? _settings.Notifications.IsMuted(privateChat)
                    : _settings.Notifications.Scope.TryGetValue(typeof(NotificationSettingsScopePrivateChats), out var scope) && scope.MuteFor > 0;
            }

            return _clientService.TryGetChat(sender, out Chat chat) && _settings.Notifications.IsMuted(chat);
        }

        private long GetSenderSoundId(MessageSender sender)
        {
            if (sender is MessageSenderUser user)
            {
                return _clientService.TryGetChatFromUser(user.UserId, out Chat privateChat)
                    ? _settings.Notifications.GetSoundId(privateChat)
                    : _settings.Notifications.Scope.TryGetValue(typeof(NotificationSettingsScopePrivateChats), out var scope) ? scope.SoundId : -1;
            }

            return _clientService.TryGetChat(sender, out Chat chat) ? _settings.Notifications.GetSoundId(chat) : -1;
        }

        public async Task PlayOtherChatSoundAsync(Chat chat, Message message)
        {
            var mention = IsMentionNotification(chat, message);
            var effect = mention ? SoundEffect.Mention : SoundEffect.ReceivedOtherChat;
            var soundId = mention ? GetSenderSoundId(message.SenderId) : _settings.Notifications.GetSoundId(chat);
            if (soundId == 0 || !CanPlaySound(effect))
            {
                return;
            }

            var file = await GetSoundFileAsync(soundId);
            _ = Task.Run(() =>
            {
                if (file != null)
                {
                    SoundEffects.Play(file);
                }
                else
                {
                    SoundEffects.Play(effect);
                }
            });
        }

        // Null leaves the sound to Windows, or to the chat's own notification sound.
        private SoundEffect? GetToastSound(bool isCurrentChat, bool isMention, bool hasOwnSound)
        {
            if (!_settings.Notifications.InAppSounds)
            {
                return null;
            }

            if (isCurrentChat)
            {
                return isMention ? SoundEffect.Mention : SoundEffect.Received;
            }

            if (isMention && !hasOwnSound)
            {
                return SoundEffect.Mention;
            }

            return AppSettings.VirtualBufferEnabled && !hasOwnSound
                ? SoundEffect.ReceivedOtherChat
                : null;
        }

        // For when no window that shows chats is active: the current chat is then the buffer's, or one left open.
        private void RunWithIsCurrentChat(Chat chat, Message message, Action<bool> action)
        {
            if (AppSettings.VirtualBufferEnabled)
            {
                action(VirtualBufferHost.Current.IsSelectedChat(_sessionService.Id, chat.Id));
                return;
            }

            var windows = WindowContext.Snapshot();
            if (windows.Length == 0)
            {
                action(false);
                return;
            }

            // Every window runs on the same thread.
            windows[0].Dispatcher.Dispatch(() => action(windows.Any(x => IsShowing(x.GetNavigationService(), _sessionService.Id, message))));
        }
    }
}
#endif
