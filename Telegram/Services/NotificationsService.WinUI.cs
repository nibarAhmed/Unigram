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

        public async Task PlayOtherChatSoundAsync(Chat chat)
        {
            var soundId = _settings.Notifications.GetSoundId(chat);
            if (soundId == 0 || !CanPlaySound(SoundEffect.ReceivedOtherChat))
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
                    SoundEffects.Play(SoundEffect.ReceivedOtherChat);
                }
            });
        }

        // Null leaves the sound to Windows, or to the chat's own notification sound.
        private SoundEffect? GetToastSound(bool isCurrentChat, bool hasOwnSound)
        {
            if (!_settings.Notifications.InAppSounds)
            {
                return null;
            }

            if (isCurrentChat)
            {
                return SoundEffect.Received;
            }

            return AppSettings.VirtualBufferEnabled && !hasOwnSound
                ? SoundEffect.ReceivedOtherChat
                : null;
        }

        // For when no window is active: the current chat is then the buffer's, or one left open.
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
