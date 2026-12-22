//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Telegram.Common;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.VirtualBuffer.Core;

namespace Telegram.VirtualBuffer
{
    /// <summary>Announces who comes online or goes offline in the groups of one account it is turned on for.</summary>
    internal sealed class GroupPresence : IDisposable
    {
        private const int MembersLimit = 200;

        private readonly VirtualBufferHost _host;
        private readonly ISession _session;
        private readonly DispatcherQueue _dispatcher;
        private readonly DispatcherQueueTimer _timer;
        private readonly GroupPresenceTracker _tracker = new();
        private readonly Dictionary<SoundEffect, ulong> _lastPlayed = new();
        private bool _disposed;

        public GroupPresence(VirtualBufferHost host, ISession session, DispatcherQueue dispatcher)
        {
            _host = host;
            _session = session;
            _dispatcher = dispatcher;

            session.Aggregator
                .Subscribe<UpdateUserStatus>(this, Handle)
                .Subscribe<UpdateConnectionState>(Handle);

            // Telegram only pushes the status of some members, mostly contacts. Asking for the
            // recent members of a group makes TDLib learn the status of the others.
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMinutes(1);
            _timer.Tick += OnTick;
            _timer.Start();

            RefreshAll();
        }

        public void Dispose()
        {
            _disposed = true;
            _timer.Stop();
            _timer.Tick -= OnTick;
            _session.Aggregator.Unsubscribe(this);
        }

        public async Task ToggleAsync(Chat chat)
        {
            var settings = _session.Settings.Notifications;
            if (settings.IsPresenceAnnounced(chat.Id))
            {
                settings.SetPresenceAnnounced(chat.Id, false);
                _tracker.RemoveGroup(chat.Id);
                _host.Speak(Strings.VirtualBufferPresenceTurnedOff, isHotkeyReply: false);
                return;
            }

            var members = await GetMembersAsync(chat);
            if (_disposed)
            {
                return;
            }

            if (members == null)
            {
                _host.Speak(Strings.VirtualBufferPresenceMembersHidden, isHotkeyReply: false);
                return;
            }

            settings.SetPresenceAnnounced(chat.Id, true);
            _host.Speak(CanAnnounce(chat.Id)
                ? Strings.VirtualBufferPresenceTurnedOn
                : Strings.VirtualBufferPresenceTurnedOnMuted, isHotkeyReply: false);

            Update(chat.Id, members);
        }

        private void OnTick(DispatcherQueueTimer sender, object args)
        {
            RefreshAll();
        }

        private void Handle(UpdateUserStatus update)
        {
            if (_session.Settings.Notifications.PresenceChats.Count > 0)
            {
                _dispatcher.TryEnqueue(() =>
                {
                    if (!_disposed && IsTrackable(update.UserId) && _tracker.UpdateStatus(update.UserId, IsOnline(update.Status)) is PresenceChange change)
                    {
                        Announce(change);
                    }
                });
            }
        }

        private void Handle(UpdateConnectionState update)
        {
            _dispatcher.TryEnqueue(() =>
            {
                // What changed while disconnected is old news, and can be the whole group at once.
                _tracker.Clear();
                RefreshAll();
            });
        }

        private void RefreshAll()
        {
            foreach (var chatId in _session.Settings.Notifications.PresenceChats)
            {
                _ = RefreshAsync(chatId);
            }
        }

        private async Task RefreshAsync(long chatId)
        {
            // After a restart, only the chats at the top of the list are loaded.
            if (!_session.ClientService.TryGetChat(chatId, out Chat chat))
            {
                await VirtualBufferHost.SendWithTimeoutAsync(_session.ClientService, new GetChat(chatId), 10_000);
            }

            if (!CanTrack(chatId) || !_session.ClientService.TryGetChat(chatId, out chat))
            {
                _tracker.RemoveGroup(chatId);
                return;
            }

            Update(chatId, await GetMembersAsync(chat));
        }

        private void Update(long chatId, Vector<ChatMember> members)
        {
            if (members == null || !CanTrack(chatId))
            {
                return;
            }

            var statuses = members
                .Select(x => x.MemberId)
                .OfType<MessageSenderUser>()
                .Where(x => IsTrackable(x.UserId))
                .Select(x => (x.UserId, IsOnline(_session.ClientService.GetUser(x.UserId).Status)))
                .ToList();

            foreach (var change in _tracker.UpdateMembers(chatId, statuses))
            {
                Announce(change);
            }
        }

        private async Task<Vector<ChatMember>> GetMembersAsync(Chat chat)
        {
            Function request = chat.Type switch
            {
                ChatTypeSupergroup supergroup => new GetSupergroupMembers(supergroup.SupergroupId, new SupergroupMembersFilterRecent(), 0, MembersLimit),
                ChatTypeBasicGroup basicGroup => new GetBasicGroupFullInfo(basicGroup.BasicGroupId),
                _ => null
            };

            if (request == null)
            {
                return null;
            }

            return await VirtualBufferHost.SendWithTimeoutAsync(_session.ClientService, request, 10_000) switch
            {
                ChatMembers recent => recent.Members,
                BasicGroupFullInfo fullInfo => fullInfo.Members,
                _ => null
            };
        }

        private bool CanTrack(long chatId)
        {
            return !_disposed
                && _session.ClientService.ConnectionState is ConnectionStateReady
                && _session.Settings.Notifications.IsPresenceAnnounced(chatId)
                && _host.GetWindowState() != VirtualBufferWindowState.Locked
                && CanAnnounce(chatId);
        }

        private bool CanAnnounce(long chatId)
        {
            return AppSettings.VirtualBufferSpeechMode != VirtualBufferSpeechMode.Muted
                && (_session.IsActive || AppSettings.IsAllAccountsNotifications)
                && _session.ClientService.TryGetChat(chatId, out Chat chat)
                && !_session.ClientService.Notifications.IsMuted(chat);
        }

        private bool IsTrackable(long userId)
        {
            return userId != _session.ClientService.Options.MyId
                && _session.ClientService.TryGetUser(userId, out User user)
                && user.Type is UserTypeRegular;
        }

        private static bool? IsOnline(UserStatus status)
        {
            return status switch
            {
                UserStatusOnline => true,
                UserStatusOffline => false,
                _ => null
            };
        }

        private void Announce(PresenceChange change)
        {
            if (!_session.Settings.Notifications.PresenceChats.Any(x => _tracker.IsMember(x, change.UserId) && CanTrack(x)))
            {
                return;
            }

            var name = _session.ClientService.GetUser(change.UserId).FullName();
            var route = _host.Speak(string.Format(change.IsOnline ? Strings.VirtualBufferPresenceOnline : Strings.VirtualBufferPresenceOffline, name), isHotkeyReply: false);

            if (route != SpeechRoute.Silent)
            {
                PlaySound(change.IsOnline ? SoundEffect.PresenceOnline : SoundEffect.PresenceOffline);
            }
        }

        private void PlaySound(SoundEffect effect)
        {
            var now = Logger.TickCount;
            if (!_session.Settings.Notifications.InAppSounds || (_lastPlayed.TryGetValue(effect, out var last) && now - last < 500))
            {
                return;
            }

            _lastPlayed[effect] = now;
            Task.Run(() => SoundEffects.Play(effect));
        }
    }
}
#endif
