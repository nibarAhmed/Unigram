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
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Media;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Common.Recording;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Controls.Chats;
using Telegram.Controls.Messages;
using Telegram.Controls.Messages.Content;
using Telegram.Converters;
using Telegram.Host;
using Telegram.Native.Calls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Calls;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Delegates;
using Telegram.VirtualBuffer.Core;
using Telegram.Views;
using Telegram.Views.Host;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.UI.Xaml.Input;

namespace Telegram.VirtualBuffer
{
    internal sealed partial class VirtualBufferHost : IDisposable
    {
        private readonly struct TimelineItem
        {
            public TimelineItem(long id, Message message, DateTime? dividerDate)
            {
                Id = id;
                Message = message;
                DividerDate = dividerDate;
            }

            public long Id { get; }
            public Message Message { get; }
            public DateTime? DividerDate { get; }
        }

        private static long GetDateDividerId(DateTime localDate)
        {
            return -((long)localDate.Year * 10000L + localDate.Month * 100L + localDate.Day);
        }

        private static List<TimelineItem> BuildTimeline(ChatMessageBuffer buffer, long cursorId)
        {
            var items = new List<TimelineItem>(buffer.Messages.Count + 8);
            DateTime? currentDay = null;

            foreach (var message in buffer.Messages)
            {
                var localDate = Formatter.ToLocalTime(message.Date).Date;
                if (currentDay != localDate)
                {
                    currentDay = localDate;
                    items.Add(new TimelineItem(GetDateDividerId(localDate), null, localDate));
                }

                items.Add(new TimelineItem(message.Id, message, null));
            }

            // Like Unigram, the oldest loaded message has no date above it until the chat's start is loaded.
            if (buffer.HasMoreOlderHistory && items.Count > 0 && items[0].Id != cursorId)
            {
                items.RemoveAt(0);
            }

            return items;
        }

        private sealed class ChatMessageBuffer
        {
            public List<Message> Messages { get; } = new();
            public bool HasMoreOlderHistory { get; set; } = true;
            public bool HasMoreNewerHistory { get; set; }
            public bool InitialLoaded { get; set; }
            public (long DividerId, long MessageBelowId) FocusedDivider { get; set; }
        }

        private sealed class SessionSubscription : IDisposable
        {
            private readonly VirtualBufferHost _host;
            public ISession Session { get; }

            public SessionSubscription(VirtualBufferHost host, ISession session)
            {
                _host = host;
                Session = session;

                session.Aggregator
                    .Subscribe<UpdateNewMessage>(this, Handle)
                    .Subscribe<UpdateMessageContent>(Handle)
                    .Subscribe<UpdateMessageContentOpened>(Handle)
                    .Subscribe<UpdateMessageEdited>(Handle)
                    .Subscribe<UpdateMessageInteractionInfo>(Handle)
                    .Subscribe<UpdateMessageSendSucceeded>(Handle)
                    .Subscribe<UpdateMessageSendFailed>(Handle)
                    .Subscribe<UpdateDeleteMessages>(Handle)
                    .Subscribe<UpdateChatLastMessage>(Handle);
            }

            private void Handle(UpdateNewMessage update) => _host.OnNewMessage(Session, update);
            private void Handle(UpdateMessageContent update) => _host.UpdateCachedMessage(Session, update.ChatId, update.MessageId, message => message.Content = update.NewContent);
            private void Handle(UpdateMessageContentOpened update) => _host.UpdateCachedMessage(Session, update.ChatId, update.MessageId, message =>
            {
                if (message.Content is MessageVoiceNote voiceNote)
                {
                    voiceNote.IsListened = true;
                }
                else if (message.Content is MessageVideoNote videoNote)
                {
                    videoNote.IsViewed = true;
                }
            });
            private void Handle(UpdateMessageEdited update) => _host.UpdateCachedMessage(Session, update.ChatId, update.MessageId, message =>
            {
                message.EditDate = update.EditDate;
                message.ReplyMarkup = update.ReplyMarkup;
            });
            private void Handle(UpdateMessageInteractionInfo update) => _host.UpdateCachedMessage(Session, update.ChatId, update.MessageId, message => message.InteractionInfo = update.InteractionInfo);
            private void Handle(UpdateMessageSendSucceeded update) => _host.OnMessageSent(Session, update.Message, update.OldMessageId);
            private void Handle(UpdateMessageSendFailed update) => _host.OnMessageSent(Session, update.Message, update.OldMessageId);
            private void Handle(UpdateDeleteMessages update) => _host.OnDeleteMessages(Session, update);
            private void Handle(UpdateChatLastMessage update) => _host.OnChatLastMessage(Session, update);

            public void Dispose()
            {
                Session.Aggregator.Unsubscribe(this);
            }
        }

        public static VirtualBufferHost Current { get; } = new();

        private const double ComposerWidth = 540;
        private const double ToolWindowHeight = 500;

        private readonly VirtualBufferState _state = new();
        private readonly Dictionary<(int SessionId, long ChatId), ChatMessageBuffer> _buffers = new();
        private readonly Dictionary<int, SessionSubscription> _subscriptions = new();
        private readonly SemaphoreSlim _navGate = new(1, 1);
        private readonly SemaphoreSlim _announceGate = new(1, 1);
        private DispatcherQueue _dispatcher;
        private GlobalHotkeyManager _hotkeys;
        private PrismSpeechEngine _prism;
        private OnlinePresence _presence;
        private Task<WindowContext> _activeWindow;

        // Parked between uses, since building a window takes most of the time it takes to open one.
        private QuickComposerWindow _composer;
        private int _activationEpoch;
        private bool _started;
        private bool _active;
        private bool _disposed;

        private VirtualBufferHost()
        {
        }

        public void Start(DispatcherQueue dispatcher)
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
            _dispatcher = dispatcher;
            AppSettings.VirtualBufferSettingsChanged += OnVirtualBufferSettingsChanged;

            if (AppSettings.VirtualBufferEnabled)
            {
                _dispatcher?.TryEnqueue(Activate);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            AppSettings.VirtualBufferSettingsChanged -= OnVirtualBufferSettingsChanged;
            Deactivate();
        }

        private void OnVirtualBufferSettingsChanged(object sender, EventArgs e)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (_disposed)
                {
                    return;
                }

                if (AppSettings.VirtualBufferEnabled && !_active)
                {
                    Activate();
                }
                else if (!AppSettings.VirtualBufferEnabled && _active)
                {
                    Deactivate();
                }

                UpdatePresence();
            });
        }

        private void UpdatePresence()
        {
            if (_active && AppSettings.VirtualBufferStayOnline)
            {
                _presence ??= new OnlinePresence(_dispatcher, _hotkeys);
                _presence.Update();
            }
            else
            {
                _presence?.Dispose();
                _presence = null;
            }
        }

        public bool IsSelectedChat(int sessionId, long chatId)
        {
            return _state.IsSelectedChat(sessionId, chatId);
        }

        // False when the online status of this session is left to its window's activation.
        public bool TryUpdateOnline(ISession session)
        {
            var presence = _presence;
            if (presence == null || LifetimeService.Current.ActiveItem != session)
            {
                return false;
            }

            presence.Update();
            return true;
        }

        private async void Activate()
        {
            if (_active || _disposed)
            {
                return;
            }

            _active = true;
            int epoch = ++_activationEpoch;

            _prism = new PrismSpeechEngine();
            _hotkeys = new GlobalHotkeyManager();
            _hotkeys.HotkeyPressed += OnHotkeyPressed;
            _hotkeys.SessionLockChanged += OnSessionLockChanged;
            _hotkeys.Start();
            _prism.SetLocked(_hotkeys.IsSessionLocked);
            UpdatePresence();

            LifetimeService.Current.SessionsChanged += OnSessionsChanged;
            BackgroundMode.Trimmed += OnTrimmed;
            FocusManager.GotFocus += OnGotFocus;

            if (LifetimeService.Current.Shortcuts is ShortcutsService shortcuts)
            {
                await shortcuts.InitializeAsync();
                if (!_active || _disposed || epoch != _activationEpoch)
                {
                    return;
                }

                shortcuts.GlobalBindingsChanged += OnGlobalBindingsChanged;
                _hotkeys.AcceptAddonCommands(shortcuts.GetVirtualBufferAddonCommands());
            }

            EnsureSessionSubscriptions();
            ApplyGlobalHotkeys(announceConflicts: true);

            await ViewService.WaitForMainWindowAsync();
            _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, PrepareComposer);
        }

        private void Deactivate()
        {
            if (!_active)
            {
                return;
            }

            _active = false;
            _activationEpoch++;
            UpdatePresence();

            LifetimeService.Current.SessionsChanged -= OnSessionsChanged;
            BackgroundMode.Trimmed -= OnTrimmed;

            // Disposed after Application.Start returns: XAML is gone, and this would throw.
            if (!_disposed)
            {
                FocusManager.GotFocus -= OnGotFocus;
                CloseComposer();
            }

            if (LifetimeService.Current.Shortcuts is ShortcutsService shortcuts)
            {
                shortcuts.GlobalBindingsChanged -= OnGlobalBindingsChanged;
            }

            if (_hotkeys != null)
            {
                _hotkeys.HotkeyPressed -= OnHotkeyPressed;
                _hotkeys.SessionLockChanged -= OnSessionLockChanged;
                _hotkeys.Dispose();
                _hotkeys = null;
            }

            StopPreviewPlayer();
            CleanupRecordSession(cancel: true);

            foreach (var sub in _subscriptions.Values)
            {
                sub.Dispose();
            }
            _subscriptions.Clear();
            _buffers.Clear();
            _notFollowedFrom = default;
            _leftBehindAt = null;

            _prism?.Dispose();
            _prism = null;
        }

        private void OnSessionsChanged(object sender, EventArgs e)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (_active)
                {
                    EnsureSessionSubscriptions();

                    if (_composer != null && !LifetimeService.Current.Items.Contains(_composer.Session))
                    {
                        CloseComposer();
                    }
                }
            });
        }

        private void OnGlobalBindingsChanged(object sender, EventArgs e)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (_active)
                {
                    ApplyGlobalHotkeys(announceConflicts: true);
                }
            });
        }

        private void ApplyGlobalHotkeys(bool announceConflicts)
        {
            if (_hotkeys == null || LifetimeService.Current.Shortcuts is not ShortcutsService shortcuts)
            {
                return;
            }

            var specs = shortcuts.GetVirtualBufferHotkeySpecs();
            var conflicts = _hotkeys.ApplyBindings(specs);
            if (announceConflicts && conflicts.Count > 0)
            {
                var names = string.Join(", ", conflicts.Select(x => x.Label));
                Speak(string.Format(Strings.VirtualBufferShortcutConflict, names), isHotkeyReply: true);
            }
        }

        private void OnSessionLockChanged(bool locked)
        {
            _prism?.SetLocked(locked);
            _presence?.Update();
        }

        private void EnsureSessionSubscriptions()
        {
            var sessions = LifetimeService.Current.Items;
            var activeIds = new HashSet<int>();

            foreach (var session in sessions)
            {
                activeIds.Add(session.Id);
                if (!_subscriptions.ContainsKey(session.Id))
                {
                    _subscriptions[session.Id] = new SessionSubscription(this, session);
                }
            }

            var stale = _subscriptions.Keys.Where(id => !activeIds.Contains(id)).ToList();
            foreach (var id in stale)
            {
                _subscriptions[id].Dispose();
                _subscriptions.Remove(id);
            }

            if (_state.ActiveSessionId == 0 && LifetimeService.Current.ActiveItem != null)
            {
                _state.SetActiveSession(LifetimeService.Current.ActiveItem.Id);
            }
        }

        private ISession GetActiveSession()
        {
            EnsureSessionSubscriptions();

            var sessions = LifetimeService.Current.Items;
            if (sessions.Count == 0)
            {
                return null;
            }

            var match = sessions.FirstOrDefault(x => x.Id == _state.ActiveSessionId);
            if (match != null)
            {
                return match;
            }

            var active = LifetimeService.Current.ActiveItem ?? sessions[0];
            _state.SetActiveSession(active.Id);
            return active;
        }

        private VirtualBufferWindowState GetWindowState()
        {
            if (_hotkeys?.IsSessionLocked == true || LifetimeService.Current.Passcode.IsLockscreenRequired)
            {
                return VirtualBufferWindowState.Locked;
            }

            var active = WindowContext.Active;
            if (active != null && active.IsForeground && GlobalHotkeyManager.IsCurrentProcessForeground())
            {
                return VirtualBufferWindowState.Foreground;
            }

            return VirtualBufferWindowState.Background;
        }

        private SpeechRoute Speak(string text, bool isHotkeyReply)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return SpeechRoute.Silent;
            }

            var windowState = GetWindowState();
            var route = VirtualBufferRouter.RouteSpeech(windowState);

            switch (route)
            {
                case SpeechRoute.Silent:
                    return route;

                case SpeechRoute.Uia:
                    if (!RaiseUiaNotification(text, isHotkeyReply))
                    {
                        _prism?.Speak(text, interrupt: isHotkeyReply);
                        return SpeechRoute.Prism;
                    }
                    return route;

                case SpeechRoute.Prism:
                    _prism?.Speak(text, interrupt: isHotkeyReply);
                    return route;
            }

            return route;
        }

        private static bool RaiseUiaNotification(string text, bool interrupt)
        {
            var window = WindowContext.Active ?? WindowContext.Main;
            if (window == null)
            {
                return false;
            }

            UIElement target = window.XamlRoot != null
                ? FocusManager.GetFocusedElement(window.XamlRoot) as UIElement ?? window.Content as UIElement
                : window.Content as UIElement;

            if (target != null)
            {
                var peer = FrameworkElementAutomationPeer.FromElement(target)
                    ?? FrameworkElementAutomationPeer.CreatePeerForElement(target);
                if (peer != null)
                {
                    peer.RaiseNotificationEvent(
                        AutomationNotificationKind.Other,
                        interrupt ? AutomationNotificationProcessing.ImportantMostRecent : AutomationNotificationProcessing.All,
                        text,
                        "VirtualBuffer");
                    return true;
                }
            }

            return false;
        }

        private async void OnHotkeyPressed(ShortcutCommand command)
        {
            if (!_active || _hotkeys?.IsSessionLocked == true)
            {
                return;
            }

            _presence?.Update();

            if (LifetimeService.Current.Shortcuts.IsRecording)
            {
                return;
            }

            if (LifetimeService.Current.Passcode.IsLockscreenRequired
                && command is not (ShortcutCommand.VirtualBufferShowWindow
                    or ShortcutCommand.VirtualBufferAcceptCall
                    or ShortcutCommand.VirtualBufferHangUpCall
                    or ShortcutCommand.VirtualBufferMuteCall))
            {
                return;
            }

            try
            {
                // While a step is still being followed, the window is behind the buffer.
                if (_navGate.CurrentCount > 0 && GetWindowState() == VirtualBufferWindowState.Foreground)
                {
                    SyncFromOpenWindow();
                }

                switch (command)
                {
                    case ShortcutCommand.VirtualBufferPrevAccount:
                        await RunChatSwitchAsync(() => HandleStepAccountAsync(-1));
                        break;
                    case ShortcutCommand.VirtualBufferNextAccount:
                        await RunChatSwitchAsync(() => HandleStepAccountAsync(1));
                        break;

                    case ShortcutCommand.VirtualBufferPrevChat:
                        await RunChatSwitchAsync(() => HandleChatNavAsync(delta: -1, edge: 0));
                        break;
                    case ShortcutCommand.VirtualBufferNextChat:
                        await RunChatSwitchAsync(() => HandleChatNavAsync(delta: 1, edge: 0));
                        break;
                    case ShortcutCommand.VirtualBufferFirstChat:
                        await RunChatSwitchAsync(() => HandleChatNavAsync(delta: 0, edge: -1));
                        break;
                    case ShortcutCommand.VirtualBufferLastChat:
                        await RunChatSwitchAsync(() => HandleChatNavAsync(delta: 0, edge: 1));
                        break;

                    case ShortcutCommand.VirtualBufferPrevMessage:
                        await RunSerializedNavAsync(() => HandleMessageNavAsync(delta: -1, edge: 0));
                        break;
                    case ShortcutCommand.VirtualBufferNextMessage:
                        await RunSerializedNavAsync(() => HandleMessageNavAsync(delta: 1, edge: 0));
                        break;
                    case ShortcutCommand.VirtualBufferFirstMessage:
                        await RunSerializedNavAsync(() => HandleMessageNavAsync(delta: 0, edge: -1));
                        break;
                    case ShortcutCommand.VirtualBufferLastMessage:
                        await RunSerializedNavAsync(() => HandleMessageNavAsync(delta: 0, edge: 1));
                        break;

                    case ShortcutCommand.VirtualBufferQuickCompose:
                        await HandleQuickComposeAsync(reply: false);
                        break;
                    case ShortcutCommand.VirtualBufferQuickReply:
                        await HandleQuickComposeAsync(reply: true);
                        break;
                    case ShortcutCommand.VirtualBufferOpenLink:
                        await HandleOpenLinkAsync();
                        break;

                    case ShortcutCommand.VirtualBufferPlayPause:
                        await HandlePlayPauseAsync();
                        break;
                    case ShortcutCommand.VirtualBufferCycleSpeed:
                        HandleCycleSpeed();
                        break;
                    case ShortcutCommand.VirtualBufferRecordPauseResume:
                        await HandleRecordPauseResumeAsync();
                        break;
                    case ShortcutCommand.VirtualBufferSendRecording:
                        HandleSendRecording();
                        break;
                    case ShortcutCommand.VirtualBufferDiscardRecording:
                        HandleDiscardRecording();
                        break;

                    case ShortcutCommand.VirtualBufferAcceptCall:
                        HandleAcceptCall();
                        break;
                    case ShortcutCommand.VirtualBufferHangUpCall:
                        HandleHangUpCall();
                        break;
                    case ShortcutCommand.VirtualBufferMuteCall:
                        HandleMuteCall();
                        break;

                    case ShortcutCommand.VirtualBufferShowWindow:
                        await HandleShowWindowAsync();
                        break;
                    case ShortcutCommand.VirtualBufferCycleNotificationMode:
                        HandleCycleNotificationMode();
                        break;
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        private async Task RunSerializedNavAsync(Func<Task> action)
        {
            await _navGate.WaitAsync();
            try
            {
                if (_active)
                {
                    await action();
                }
            }
            finally
            {
                _navGate.Release();
            }
        }

        private Task RunChatSwitchAsync(Func<Task> action)
        {
            return RunSerializedNavAsync(async () =>
            {
                if (_activeWindow != null && (await _activeWindow).Content is QuickComposerWindow)
                {
                    Speak(Strings.VirtualBufferComposerOpen, isHotkeyReply: true);
                    return;
                }

                await action();
            });
        }

        private async Task HandleStepAccountAsync(int delta)
        {
            EnsureSessionSubscriptions();
            var sessions = LifetimeService.Current.Items;
            var ids = sessions.Select(x => x.Id).ToList();
            var nav = _state.StepAccount(ids, delta);

            if (nav.Status == VirtualBufferNavStatus.Unavailable)
            {
                Speak(Strings.VirtualBufferOnlyOneAccount, isHotkeyReply: true);
                return;
            }

            var target = sessions.FirstOrDefault(x => x.Id == nav.Value);
            if (target == null)
            {
                return;
            }

            if ((WindowContext.Main ?? WindowContext.Active)?.Content is RootWindow root)
            {
                root.Switch(target);
            }
            else
            {
                LifetimeService.Current.ActiveItem = target;
            }

            var clientService = target.ClientService;
            string accountName = clientService.TryGetUser(clientService.Options.MyId, out User me)
                ? me.FullName()
                : string.Format(Strings.VirtualBufferAccountFallback, target.Id);

            var chats = await clientService.GetChatListAsync(new ChatListMain(), 0, 200);
            int chatCount = chats?.ChatIds?.Count ?? 0;

            string prefix = BoundaryPrefix(nav, edge: 0);

            string currentChatText = string.Empty;
            if (chatCount > 0)
            {
                long selectedChatId = _state.SelectedChatId;
                if (selectedChatId == 0 || !chats.ChatIds.Contains(selectedChatId))
                {
                    _state.SyncSelectedChat(target.Id, chats.ChatIds[0]);
                    selectedChatId = chats.ChatIds[0];
                }

                if (clientService.TryGetChat(selectedChatId, out Chat chat))
                {
                    currentChatText = ". " + FormatChatForSpeech(clientService, chat);
                }
            }

            if (GetWindowToFollow(target) is { } window && window == WindowContext.Main)
            {
                await FollowBufferAsync(target, window);
            }
            else
            {
                _leftBehindAt = GetWindowPosition(WindowContext.Main);
            }

            Speak($"{prefix}{accountName}, {Locale.Declension(Strings.R.Chats, chatCount)}{currentChatText}", isHotkeyReply: true);
        }

        private async Task HandleChatNavAsync(int delta, int edge)
        {
            var session = GetActiveSession();
            if (session == null)
            {
                return;
            }

            var clientService = session.ClientService;
            var chats = await clientService.GetChatListAsync(new ChatListMain(), 0, 200);
            var chatIds = chats?.ChatIds ?? (IReadOnlyList<long>)Array.Empty<long>();

            VirtualBufferNavResult<long> nav = edge switch
            {
                < 0 => _state.FirstChat(chatIds),
                > 0 => _state.LastChat(chatIds),
                _ => _state.StepChat(chatIds, delta)
            };

            if (nav.Status == VirtualBufferNavStatus.Empty)
            {
                Speak(Strings.VirtualBufferNoChats, isHotkeyReply: true);
                return;
            }

            if (!clientService.TryGetChat(nav.Value, out Chat chat))
            {
                return;
            }

            string text = FormatChatForSpeech(clientService, chat);
            string prefix = BoundaryPrefix(nav, edge);

            // Last, because NVDA's UnigramPlus add-on silences speech when a list item gets focus.
            string focused = await FollowChatAsync(session, chat);
            Speak(prefix + (string.IsNullOrEmpty(focused) ? text : $"{text}. {focused}"), isHotkeyReply: true);
        }

        private static string BoundaryPrefix<T>(VirtualBufferNavResult<T> nav, int edge, bool hasMore = false)
        {
            if (!nav.IsAtEnd(edge, hasMore))
            {
                return string.Empty;
            }

            return (edge < 0 || nav.Status == VirtualBufferNavStatus.BoundaryTop ? Strings.VirtualBufferTop : Strings.VirtualBufferBottom) + ". ";
        }

        private static string FormatChatForSpeech(IClientService clientService, Chat chat)
        {
            if (AppSettings.VirtualBufferUseUnigramChatFormat)
            {
                return ChatCell.UpdateAutomation(clientService, chat, chat.LastMessage, new ChatListMain());
            }

            string type = GetChatTypeLabel(clientService, chat);

            string unread = null;
            if (chat.UnreadCount > 0)
            {
                unread = Locale.Declension(Strings.R.NewMessages, chat.UnreadCount);
            }
            else if (chat.IsMarkedAsUnread)
            {
                unread = Strings.VirtualBufferUnreadLabel;
            }

            string mentions = chat.UnreadMentionCount > 0
                ? Locale.Declension(Strings.R.AccDescrMentionCount, chat.UnreadMentionCount)
                : null;

            string muted = clientService.Notifications.IsMuted(chat)
                ? Strings.AccDescrNotificationsMuted
                : null;

            string pinned = (chat.GetPosition(new ChatListMain())?.IsPinned ?? false)
                ? Strings.AccDescrChatPinned
                : null;

            string draft = chat.DraftMessage?.Content is DraftMessageContentText draftText && !string.IsNullOrWhiteSpace(draftText.Text?.Text)
                ? $"{Strings.Draft}: {draftText.Text.Text.Trim()}"
                : null;

            string last = FormatChatLastMessage(clientService, chat, chat.LastMessage);
            string time = chat.LastMessage != null ? Locale.FormatDateAudio(chat.LastMessage.Date) : null;

            var fields = new ChatFormatFields
            {
                Type = type,
                Title = clientService.GetTitle(chat),
                Unread = unread,
                Mentions = mentions,
                Muted = muted,
                Pinned = pinned,
                Draft = draft,
                Last = last,
                Time = time
            };

            return ChatFormatTemplate.Format(AppSettings.VirtualBufferChatFormatParts, in fields);
        }

        private static string GetChatTypeLabel(IClientService clientService, Chat chat)
        {
            if (chat.Type is ChatTypeSecret)
            {
                return Strings.AccDescrSecretChat;
            }

            if (chat.Type is ChatTypePrivate)
            {
                var user = clientService.GetUser(chat);
                return user?.Type is UserTypeBot ? Strings.Bot : null;
            }

            if (chat.Type is ChatTypeSupergroup super && super.IsChannel)
            {
                return Strings.AccDescrChannel;
            }

            return Strings.AccDescrGroup;
        }

        private static string FormatChatLastMessage(IClientService clientService, Chat chat, Message message)
        {
            if (message == null || chat.Type is ChatTypeSecret)
            {
                return null;
            }

            string from = ChatCell.UpdateFromLabel(clientService, chat, message).Replace("\u200B", string.Empty);
            if (message.Content.IsService())
            {
                return from;
            }

            string summary = Automation.GetSummary(clientService, message);
            return string.IsNullOrWhiteSpace(summary) ? null : from + summary;
        }

        private async Task HandleMessageNavAsync(int delta, int edge)
        {
            var session = GetActiveSession();
            if (session == null)
            {
                return;
            }

            long chatId = _state.SelectedChatId;
            if (chatId == 0)
            {
                Speak(Strings.VirtualBufferNoChatSelected, isHotkeyReply: true);
                return;
            }

            ChatMessageBuffer buffer;
            if (edge > 0 || _state.GetCursorMessageId(chatId) == 0)
            {
                buffer = GetOrCreateBuffer(session.Id, chatId);
                if (buffer.HasMoreNewerHistory)
                {
                    buffer.Messages.Clear();
                    buffer.InitialLoaded = false;
                    buffer.HasMoreOlderHistory = true;
                    buffer.HasMoreNewerHistory = false;
                }

                buffer = await EnsureInitialMessagesAsync(session, chatId);
            }
            else
            {
                buffer = await EnsureMessagesAroundCursorAsync(session, chatId, _state.GetCursorMessageId(chatId));
            }

            if (edge < 0 && buffer.HasMoreOlderHistory)
            {
                await LoadOlderHistoryAsync(session, chatId, buffer);
            }

            var timeline = BuildTimeline(buffer, _state.GetCursorMessageId(chatId));
            var ids = timeline.Select(item => item.Id).ToList();

            VirtualBufferNavResult<long> nav = edge switch
            {
                < 0 => _state.FirstMessage(chatId, ids),
                > 0 => _state.LastMessage(chatId, ids),
                _ => _state.StepMessage(chatId, ids, delta, buffer.HasMoreOlderHistory)
            };

            bool needsOlder = nav.Status == VirtualBufferNavStatus.NeedOlderHistory;
            bool reachedOldestLoaded = edge == 0 && delta < 0 && nav.Status == VirtualBufferNavStatus.Moved && nav.Index == 0;
            if (needsOlder || (reachedOldestLoaded && buffer.HasMoreOlderHistory))
            {
                bool loadedMore = await LoadOlderHistoryAsync(session, chatId, buffer);
                timeline = BuildTimeline(buffer, _state.GetCursorMessageId(chatId));
                ids = timeline.Select(item => item.Id).ToList();

                nav = needsOlder
                    ? _state.StepMessage(chatId, ids, delta, loadedMore && buffer.HasMoreOlderHistory)
                    : nav with { Index = ids.IndexOf(nav.Value) };
            }
            else if (edge == 0 && delta > 0 && nav.Status == VirtualBufferNavStatus.BoundaryBottom && buffer.HasMoreNewerHistory)
            {
                bool loadedNewer = await LoadNewerHistoryAsync(session, chatId, buffer);
                if (loadedNewer)
                {
                    timeline = BuildTimeline(buffer, _state.GetCursorMessageId(chatId));
                    ids = timeline.Select(item => item.Id).ToList();
                    nav = _state.StepMessage(chatId, ids, delta, buffer.HasMoreOlderHistory);
                }
            }

            if (nav.Status == VirtualBufferNavStatus.Empty)
            {
                Speak(Strings.VirtualBufferNoMessages, isHotkeyReply: true);
                return;
            }

            int landedIndex = timeline.FindIndex(item => item.Id == nav.Value);
            if (landedIndex < 0)
            {
                return;
            }

            var landed = timeline[landedIndex];
            int direction = edge != 0 ? edge : delta;
            string prefix = BoundaryPrefix(nav, edge, direction < 0 ? buffer.HasMoreOlderHistory : buffer.HasMoreNewerHistory);

            bool followed = await FollowMessageAsync(session, chatId, landed.Id);

            if (landed.DividerDate.HasValue)
            {
                string dividerText = Formatter.DayGrouping(landed.DividerDate.Value);
                Speak(prefix + (followed ? null : dividerText), isHotkeyReply: true);
                return;
            }

            var message = landed.Message;
            session.ClientService.ViewMessages(chatId, null, new long[] { message.Id }, new MessageSourceChatHistory(), forceRead: true);

            string summary = followed ? null : await FormatMessageForSpeechAsync(session, message);
            Speak(prefix + summary, isHotkeyReply: true);
        }

        private static async Task<Td.Api.Object> SendWithTimeoutAsync(IClientService clientService, Function function, int timeoutMs)
        {
            var sendTask = clientService.SendAsync(function);
            var completed = await Task.WhenAny(sendTask, Task.Delay(timeoutMs));
            return completed == sendTask ? await sendTask : null;
        }

        private async Task<ChatMessageBuffer> EnsureMessagesAroundCursorAsync(ISession session, long chatId, long cursorId)
        {
            var buffer = GetOrCreateBuffer(session.Id, chatId);
            long loadId = GetMessageToLoad(session.Id, chatId, cursorId);
            if (loadId > 0 && !buffer.Messages.Any(m => m.Id == loadId))
            {
                var response = await SendWithTimeoutAsync(session.ClientService, new GetChatHistory(chatId, loadId, -25, 50, false), 5000);
                if (response is Messages result && result.MessagesValue.Count > 0)
                {
                    buffer.Messages.Clear();
                    buffer.HasMoreOlderHistory = true;
                    MergeMessagesOldestFirst(buffer, result.MessagesValue);
                    long newestLoadedId = buffer.Messages.Count > 0 ? buffer.Messages[buffer.Messages.Count - 1].Id : 0;
                    long latestChatMessageId = session.ClientService.TryGetChat(chatId, out Chat chat) ? (chat.LastMessage?.Id ?? 0) : 0;
                    buffer.HasMoreNewerHistory = latestChatMessageId == 0 || newestLoadedId < latestChatMessageId;
                    buffer.InitialLoaded = true;
                    return buffer;
                }
            }

            return await EnsureInitialMessagesAsync(session, chatId);
        }

        private ChatMessageBuffer GetOrCreateBuffer(int sessionId, long chatId)
        {
            var key = (sessionId, chatId);
            if (!_buffers.TryGetValue(key, out var buffer))
            {
                buffer = new ChatMessageBuffer();
                _buffers[key] = buffer;
            }

            return buffer;
        }

        private async Task<ChatMessageBuffer> EnsureInitialMessagesAsync(ISession session, long chatId)
        {
            var buffer = GetOrCreateBuffer(session.Id, chatId);
            if (buffer.InitialLoaded && buffer.Messages.Count > 0)
            {
                return buffer;
            }

            if (session.ClientService.TryGetChat(chatId, out Chat chat))
            {
                if (chat.Type is ChatTypeBasicGroup basicGroup)
                {
                    await SendWithTimeoutAsync(session.ClientService, new GetBasicGroupFullInfo(basicGroup.BasicGroupId), 1000);
                }

                new MessageDelegate(session.ClientService, session.Settings).UpdateAdministrators(chat);
            }

            var response = await session.ClientService.SendAsync(new GetChatHistory(chatId, 0, 0, 50, false));
            if (response is Messages result)
            {
                if (result.MessagesValue.Count > 0)
                {
                    MergeMessagesOldestFirst(buffer, result.MessagesValue);
                }
                else
                {
                    buffer.HasMoreOlderHistory = false;
                }

                buffer.HasMoreNewerHistory = false;
                buffer.InitialLoaded = true;
            }

            return buffer;
        }

        private async Task<bool> LoadNewerHistoryAsync(ISession session, long chatId, ChatMessageBuffer buffer)
        {
            if (buffer.Messages.Count == 0)
            {
                buffer.HasMoreNewerHistory = false;
                return false;
            }

            long newestId = buffer.Messages[buffer.Messages.Count - 1].Id;
            int countBefore = buffer.Messages.Count;

            var response = await session.ClientService.SendAsync(new GetChatHistory(chatId, newestId, -50, 50, false));
            if (response is not Messages result)
            {
                return false;
            }

            if (result.MessagesValue.Count > 0)
            {
                MergeMessagesOldestFirst(buffer, result.MessagesValue);
            }

            bool added = buffer.Messages.Count > countBefore;
            long updatedNewestId = buffer.Messages[buffer.Messages.Count - 1].Id;
            long latestChatMessageId = session.ClientService.TryGetChat(chatId, out Chat chat) ? (chat.LastMessage?.Id ?? 0) : 0;
            if (!added || (latestChatMessageId > 0 && updatedNewestId >= latestChatMessageId))
            {
                buffer.HasMoreNewerHistory = false;
            }

            return added;
        }

        private async Task<bool> LoadOlderHistoryAsync(ISession session, long chatId, ChatMessageBuffer buffer)
        {
            if (buffer.Messages.Count == 0)
            {
                buffer.HasMoreOlderHistory = false;
                return false;
            }

            long oldestId = buffer.Messages[0].Id;
            int countBefore = buffer.Messages.Count;

            var response = await SendWithTimeoutAsync(session.ClientService, new GetChatHistory(chatId, oldestId, 0, 50, false), 5000);
            if (response is not Messages result)
            {
                return false;
            }

            if (result.MessagesValue.Count > 0)
            {
                MergeMessagesOldestFirst(buffer, result.MessagesValue);
            }

            bool added = buffer.Messages.Count > countBefore;
            if (!added)
            {
                buffer.HasMoreOlderHistory = false;
            }

            return added;
        }

        private static void MergeMessagesOldestFirst(ChatMessageBuffer buffer, IEnumerable<Message> incoming)
        {
            var byId = new Dictionary<long, Message>(buffer.Messages.Count);
            foreach (var msg in buffer.Messages)
            {
                byId[msg.Id] = msg;
            }

            foreach (var msg in incoming)
            {
                byId[msg.Id] = msg;
            }

            buffer.Messages.Clear();
            buffer.Messages.AddRange(byId.Values.OrderBy(m => m.Id));
        }

        private async Task<string> FormatMessageForSpeechAsync(ISession session, Message message, bool includeChatTitle = true)
        {
            string replyTo = null;
            string quote = null;

            if (message.ReplyTo is MessageReplyToMessage replyToMessage)
            {
                Message replied = null;
                if (replyToMessage.Origin != null)
                {
                    replyTo = session.ClientService.GetTitle(replyToMessage.Origin, null);
                }
                else if (replyToMessage.MessageId != 0)
                {
                    replied = FindCachedMessage(session.Id, replyToMessage.ChatId, replyToMessage.MessageId)
                        ?? await SendWithTimeoutAsync(session.ClientService, new GetRepliedMessage(message.ChatId, message.Id), 1000) as Message;
                    replyTo = replied != null ? session.ClientService.GetTitle(replied.SenderId) : null;
                }

                if (AppSettings.VirtualBufferMessageFormatParts.HasFlag(MessageAnnouncementParts.ReplyQuote))
                {
                    quote = GetReplyQuote(session.ClientService, replyToMessage, replied);
                }
            }
            else if (message.ReplyTo is MessageReplyToStory replyToStory)
            {
                replyTo = session.ClientService.GetTitle(new MessageSenderChat(replyToStory.StoryPosterChatId));
            }

            string text = FormatMessageForSpeech(session, message, replyTo, includeChatTitle);
            return string.IsNullOrEmpty(quote) ? text : $"{text}. {string.Format(Strings.VirtualBufferQuotedMessage, quote)}";
        }

        private static string GetReplyQuote(IClientService clientService, MessageReplyToMessage replyTo, Message replied)
        {
            var text = replyTo.Quote?.GetText()
                ?? (replied != null
                    ? Automation.GetSummary(clientService, replied)?.AsFormattedText()
                    : replyTo.Content != null ? ChatCell.UpdateBriefLabel(replyTo.Content, false, false, out _) : null);

            return ChatCell.TrimBriefLabel(text)?.Text.Trim(' ', ',', '\n');
        }

        private static string FormatMessageForSpeech(
            ISession session,
            Message message,
            string replyTo = null,
            bool includeChatTitle = true)
        {
            var clientService = session.ClientService;
            var chat = clientService.GetChat(message.ChatId);
            if (chat != null)
            {
                var parts = AppSettings.VirtualBufferMessageFormatParts;
                var viewModel = new MessageViewModel(clientService, null as IMessageDelegate, chat, null, null, message);

                string role = parts.HasFlag(MessageAnnouncementParts.Role) ? GetRole(session, viewModel) : null;
                string linkDescription = parts.HasFlag(MessageAnnouncementParts.LinkDescription) && message.Content is MessageText { LinkPreview: LinkPreview linkPreview }
                    ? WebPageContent.GetAutomationName(linkPreview)
                    : null;

                string bubbleName = MessageBubble.GetAutomationName(
                    viewModel,
                    replyToOriginTitle: replyTo,
                    adminTag: role,
                    linkDescription: linkDescription,
                    includeUnread: parts.HasFlag(MessageAnnouncementParts.NotSeen),
                    includeRead: false,
                    includeReactions: parts.HasFlag(MessageAnnouncementParts.Reactions));
                if (!string.IsNullOrWhiteSpace(bubbleName))
                {
                    string senderName = GetSenderName(clientService, chat, viewModel, parts, includeChatTitle);
                    return senderName == null ? bubbleName : $"{senderName}. {bubbleName}";
                }
            }

            return Automation.GetDescription(clientService, message) ?? string.Empty;
        }

        private static string GetRole(ISession session, MessageViewModel message)
        {
            if (message.SenderId is not MessageSenderUser sender)
            {
                return null;
            }

            // Unigram's title is "admin" for the ordinary members of a basic group too.
            string title = new MessageDelegate(session.ClientService, session.Settings).GetAdminTitle(message, sender.UserId, out ChatMemberRank rank);
            return rank == ChatMemberRank.Other ? message.SenderTag : title;
        }

        // Only where the message's own text leaves the sender out.
        private static string GetSenderName(IClientService clientService, Chat chat, MessageViewModel message, MessageAnnouncementParts parts, bool includeChatTitle)
        {
            if (message.IsSaved || message.IsChannelPost || message.Content.IsService())
            {
                return null;
            }

            if (message.IsOutgoing)
            {
                return parts.HasFlag(MessageAnnouncementParts.SentName) ? Strings.FromYou : null;
            }

            return includeChatTitle && parts.HasFlag(MessageAnnouncementParts.ReceivedName) && chat.Type is (ChatTypePrivate or ChatTypeSecret)
                ? clientService.GetTitle(chat)
                : null;
        }

        private VirtualBufferComposeViewModel CreateComposeViewModel(ISession session, Chat chat, MessageTopic topic = null, long replyToMessageId = 0)
        {
            var viewModel = new VirtualBufferComposeViewModel(session, chat, topic, replyToMessageId);
            viewModel.MessageSent += (s, args) => session.Resolve<INotificationsService>().PlaySound(SoundEffect.Sent);
            viewModel.SendFailed += (s, args) => Speak(Strings.VirtualBufferMessageNotSent, isHotkeyReply: true);
            return viewModel;
        }

        // The composer's pages went with the rest.
        private void OnTrimmed()
        {
            _dispatcher?.TryEnqueue(() =>
            {
                var composer = _composer;
                PrepareComposer();

                // A new one has just been made ready, and a locked one shows the passcode instead.
                if (_composer != composer || LifetimeService.Current.Passcode.IsLockscreenRequired)
                {
                    return;
                }

                if (_active && _activeWindow == null && !Array.Exists(WindowContext.Snapshot(), x => !x.IsParked))
                {
                    _composer?.Rehearse();
                }
            });
        }

        private async void PrepareComposer()
        {
            if (!_active || _activeWindow != null || LifetimeService.Current.Passcode.IsLockscreenRequired || GetActiveSession() is not { } session)
            {
                return;
            }

            try
            {
                if (HasComposerFor(session))
                {
                    return;
                }

                CloseComposer();
                await session.Resolve<IViewService>().OpenAsync(new ViewServiceOptions
                {
                    Width = ComposerWidth,
                    Height = ToolWindowHeight,
                    Content = window => CreateComposer(window, session),
                    IsParked = true
                });
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        private bool HasComposerFor(ISession session)
        {
            return _composer != null && _composer.Session == session && _composer.LanguageId == AppSettings.LanguagePackId;
        }

        private QuickComposerWindow CreateComposer(WindowContext window, ISession session)
        {
            window.Closed += OnComposerClosed;
            return _composer = new QuickComposerWindow(window, session);
        }

        private void OnComposerClosed(object sender, EventArgs e)
        {
            if (_composer?.Window == sender)
            {
                _composer = null;
            }
        }

        private void CloseComposer()
        {
            _composer?.Window.Close();
        }

        private async Task OpenComposerAsync(ISession session, Action<QuickComposerWindow, Action> open)
        {
            if (!HasComposerFor(session))
            {
                CloseComposer();
                await OpenToolWindowAsync(session, string.Empty, ComposerWidth, (window, closed) =>
                {
                    var composer = CreateComposer(window, session);
                    open(composer, closed);
                    return composer;
                });
                return;
            }

            var previousHwnd = _hotkeys?.CaptureCurrentForeground() ?? IntPtr.Zero;
            _activeWindow = Task.FromResult(_composer.Window);
            open(_composer, () => OnToolWindowClosed(previousHwnd));
            _composer.Window.Activate();
        }

        private void OnToolWindowClosed(IntPtr previousHwnd)
        {
            _activeWindow = null;
            GlobalHotkeyManager.RestoreForeground(previousHwnd);
        }

        private async Task OpenToolWindowAsync(ISession session, string title, double width, Func<WindowContext, Action, UIElement> content)
        {
            IntPtr previousHwnd = _hotkeys?.CaptureCurrentForeground() ?? IntPtr.Zero;

            async Task<WindowContext> OpenAsync()
            {
                // The view service waits for a main window, and there has never been one when the app started in the tray.
                if (!ViewService.WaitForMainWindowAsync().IsCompleted)
                {
                    await WindowContext.SwitchToMainAsync();
                }

                return await session.Resolve<IViewService>().OpenAsync(new ViewServiceOptions
                {
                    Title = title,
                    Width = width,
                    Height = ToolWindowHeight,
                    Content = window => content(window, () => OnToolWindowClosed(previousHwnd))
                });
            }

            try
            {
                _activeWindow = OpenAsync();
                await _activeWindow;
            }
            catch
            {
                _activeWindow = null;
                throw;
            }
        }

        private static DraftMessage GetDraft(IClientService clientService, Chat chat, MessageTopic topic)
        {
            if (topic == null)
            {
                return chat.DraftMessage;
            }

            if (clientService.TryGetForumTopic(chat.Id, topic, out ForumTopic forumTopic))
            {
                return forumTopic.DraftMessage;
            }

            return clientService.TryGetDirectMessagesChatTopic(chat.Id, topic, out DirectMessagesChatTopic directMessagesTopic)
                ? directMessagesTopic.DraftMessage
                : null;
        }

        private async Task HandleQuickComposeAsync(bool reply)
        {
            if (_activeWindow != null)
            {
                (await _activeWindow).Activate();
                return;
            }

            var session = GetActiveSession();
            if (session == null || !session.ClientService.TryGetChat(_state.SelectedChatId, out Chat chat))
            {
                Speak(Strings.VirtualBufferNoChatSelected, isHotkeyReply: true);
                return;
            }

            var clientService = session.ClientService;
            long replyToId = 0;
            Message replyTo = null;

            if (reply)
            {
                replyToId = _state.GetCursorMessageId(chat.Id);
                if (replyToId <= 0)
                {
                    Speak(Strings.VirtualBufferNoMessages, isHotkeyReply: true);
                    return;
                }

                replyTo = FindCachedMessage(session.Id, chat.Id, replyToId);
            }

            var topic = replyTo?.TopicId is MessageTopicForum or MessageTopicDirectMessages ? replyTo.TopicId : null;
            var draft = GetDraft(clientService, chat, topic);
            FormattedText initialText = null;

            if (draft?.Content is DraftMessageContentText draftText && !string.IsNullOrWhiteSpace(draftText.Text?.Text))
            {
                long draftReplyToId = (draft.ReplyTo as InputMessageReplyToMessage)?.MessageId ?? 0;
                if (!reply)
                {
                    initialText = draftText.Text;
                    replyToId = draftReplyToId;
                    replyTo = FindCachedMessage(session.Id, chat.Id, replyToId);
                }
                else if (draftReplyToId == 0 || draftReplyToId == replyToId)
                {
                    initialText = draftText.Text;
                }
            }

            string chatTitle = clientService.GetTitle(chat);
            string title = $"{(replyToId != 0 ? Strings.VirtualBufferQuickReply : Strings.VirtualBufferQuickCompose)} - {chatTitle}";
            string header = chatTitle;

            if (replyTo != null)
            {
                string senderName = clientService.GetTitle(replyTo.SenderId);
                title = string.Format(Strings.ReplyTo, senderName);
                if (chat.Type is not (ChatTypePrivate or ChatTypeSecret) && senderName != chatTitle)
                {
                    title += $" - {chatTitle}";
                }

                header = $"{chatTitle} — {FormatMessageForSpeech(session, replyTo, includeChatTitle: false)}";
            }

            var viewModel = CreateComposeViewModel(session, chat, topic, replyToId);
            await OpenComposerAsync(session, (composer, closed) => composer.Open(viewModel, title, header, draft, initialText, closed));
        }

        private async Task HandleOpenLinkAsync()
        {
            if (_activeWindow != null)
            {
                (await _activeWindow).Activate();
                return;
            }

            var session = GetActiveSession();
            if (session == null || _state.SelectedChatId == 0)
            {
                Speak(Strings.VirtualBufferNoChatSelected, isHotkeyReply: true);
                return;
            }

            var links = GetLinks(FindCachedMessage(session.Id, _state.SelectedChatId, _state.GetCursorMessageId(_state.SelectedChatId)));
            if (links.Count == 0)
            {
                Speak(Strings.VirtualBufferNoLinks, isHotkeyReply: true);
            }
            else if (links.Count == 1)
            {
                OpenLink(session, links[0]);
            }
            else
            {
                await OpenToolWindowAsync(session, Strings.OpenUrlTitle, 520, (window, closed) => new LinkPickerWindow(window, links, link => OpenLink(session, link), closed));
            }
        }

        private static List<MessageLink> GetLinks(Message message)
        {
            var links = new List<MessageLink>();
            var caption = message?.GetCaption();

            foreach (var entity in caption?.Entities ?? Array.Empty<TextEntity>())
            {
                string text = caption.Text.Substring(entity.Offset, entity.Length);
                string url = entity.Type switch
                {
                    TextEntityTypeUrl => text,
                    TextEntityTypeTextUrl textUrl => textUrl.Url,
                    TextEntityTypeEmailAddress => "mailto:" + text,
                    _ => null
                };

                if (url != null && !links.Any(x => x.Url == url))
                {
                    links.Add(new MessageLink(text, url));
                }
            }

            return links;
        }

        private static async void OpenLink(ISession session, MessageLink link)
        {
            try
            {
                INavigationService navigation = null;
                if (MessageHelper.TryCreateUri(link.Url, out Uri uri) && MessageHelper.IsTelegramUrl(uri))
                {
                    navigation = await SwitchToMainAsync(session);
                }

                MessageHelper.OpenUrl(session.ClientService, navigation, link.Url);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        private static async Task<INavigationService> SwitchToMainAsync(ISession session)
        {
            var main = await WindowContext.SwitchToMainAsync();
            if (main?.GetNavigationService()?.Session.Id != session.Id && main?.Content is RootWindow root)
            {
                root.Switch(session);
            }

            return main?.GetNavigationService();
        }

        private async Task HandlePlayPauseAsync()
        {
            if (_recordSession?.IsRecording == true)
            {
                if (!_recordSession.IsPaused)
                {
                    await _recordSession.TogglePauseAsync();
                    StartPreviewPlayback();
                    Speak(Strings.VirtualBufferPlaybackPlaying, isHotkeyReply: true);
                }
                else if (_previewPlaying)
                {
                    _previewPlayer?.Pause();
                    _previewPlaying = false;
                    Speak(Strings.VirtualBufferPlaybackPaused, isHotkeyReply: true);
                }
                else
                {
                    StartPreviewPlayback();
                    Speak(Strings.VirtualBufferPlaybackPlaying, isHotkeyReply: true);
                }
                return;
            }

            var playback = LifetimeService.Current.Playback;
            var session = GetActiveSession();
            long chatId = _state.SelectedChatId;
            long cursorId = _state.GetCursorMessageId(chatId);
            var message = session != null ? FindCachedMessage(session.Id, chatId, cursorId) : null;

            if (message != null && (message.Content is MessageVoiceNote or MessageAudio))
            {
                if (playback.CurrentItem is PlaybackItemMessage currentMsg && currentMsg.Id == message.Id && currentMsg.ChatId == message.ChatId)
                {
                    if (playback.IsPlaying)
                    {
                        playback.Pause();
                        Speak(Strings.VirtualBufferPlaybackPaused, isHotkeyReply: true);
                    }
                    else
                    {
                        playback.Play();
                        Speak(Strings.VirtualBufferPlaybackPlaying, isHotkeyReply: true);
                    }
                    return;
                }

                var chat = session.ClientService.GetChat(chatId);
                var wrapper = new MessageWithOwner(session.ClientService, message, chat);
                playback.Play((WindowContext.Active ?? WindowContext.Main)?.XamlRoot, wrapper);
                Speak(Strings.VirtualBufferPlaybackPlaying, isHotkeyReply: true);
                return;
            }

            if (playback.CurrentItem != null)
            {
                if (playback.IsPlaying)
                {
                    playback.Pause();
                    Speak(Strings.VirtualBufferPlaybackPaused, isHotkeyReply: true);
                }
                else
                {
                    playback.Play();
                    Speak(Strings.VirtualBufferPlaybackPlaying, isHotkeyReply: true);
                }
                return;
            }

            Speak(Strings.VirtualBufferNothingToPlay, isHotkeyReply: true);
        }

        private void HandleCycleSpeed()
        {
            var playback = LifetimeService.Current.Playback;
            double next = VirtualBufferRouter.CyclePlaybackSpeed(playback.PlaybackSpeed);
            playback.PlaybackSpeed = next;
            Speak(string.Format("{0:0.#}x", next), isHotkeyReply: true);
        }

        private void HandleCycleNotificationMode()
        {
            var next = VirtualBufferRouter.CycleSpeechMode(AppSettings.VirtualBufferSpeechMode);
            AppSettings.VirtualBufferSpeechMode = next;

            string label = next switch
            {
                VirtualBufferSpeechMode.All => Strings.VirtualBufferSpeechModeAll,
                VirtualBufferSpeechMode.MentionsRepliesAndPrivate => Strings.VirtualBufferSpeechModeMentionsRepliesPrivate,
                _ => Strings.FilterMuted
            };

            Speak(label, isHotkeyReply: true);
        }

        private void OnNewMessage(ISession session, UpdateNewMessage update)
        {
            _dispatcher?.TryEnqueue(async () =>
            {
                if (!_active || update?.Message == null || update.Message.SchedulingState != null)
                {
                    return;
                }

                var msg = update.Message;
                var buffer = GetOrCreateBuffer(session.Id, msg.ChatId);
                if (buffer.InitialLoaded && !buffer.HasMoreNewerHistory)
                {
                    // Append without moving the cursor.
                    int existing = buffer.Messages.FindIndex(m => m.Id == msg.Id);
                    if (existing >= 0)
                    {
                        buffer.Messages[existing] = msg;
                    }
                    else
                    {
                        buffer.Messages.Add(msg);
                        buffer.Messages.Sort((a, b) => a.Id.CompareTo(b.Id));
                    }
                }

                if (msg.IsOutgoing)
                {
                    return;
                }

                var notifications = session.Resolve<INotificationsService>();
                if (!session.ClientService.TryGetChat(msg.ChatId, out Chat chat) || !notifications.CanAnnounce(chat, msg))
                {
                    return;
                }

                bool isPrivate = chat.Type is ChatTypePrivate or ChatTypeSecret;
                bool isMentionOrReply = msg.ContainsUnreadMention;

                if (!VirtualBufferRouter.ShouldAnnounceIncoming(AppSettings.VirtualBufferSpeechMode, isPrivate, isMentionOrReply))
                {
                    return;
                }

                await _announceGate.WaitAsync();
                try
                {
                    // UnigramPlus reads new messages of the chat that is open in front.
                    if (GetWindowState() == VirtualBufferWindowState.Foreground
                        && WindowContext.Active.GetNavigationService() is { } navigation
                        && NotificationsService.IsShowing(navigation, session.Id, msg))
                    {
                        return;
                    }

                    if (await notifications.IsAnnouncementMutedByTopicAsync(chat, msg) || !_active)
                    {
                        return;
                    }

                    var route = Speak(await FormatIncomingMessageAsync(session, chat, msg), isHotkeyReply: false);
                    if (route != SpeechRoute.Silent && !AppSettings.VirtualBufferShowToasts)
                    {
                        // The buffer's own windows, like the quick composer, have no navigation service.
                        bool isInBuffer = route == SpeechRoute.Prism || WindowContext.Active?.GetNavigationService() == null;
                        if (isInBuffer && IsSelectedChat(session.Id, chat.Id))
                        {
                            notifications.PlaySound(notifications.IsMentionNotification(chat, msg) ? SoundEffect.Mention : SoundEffect.Received);
                        }
                        else
                        {
                            _ = notifications.PlayOtherChatSoundAsync(chat, msg);
                        }
                    }
                }
                finally
                {
                    _announceGate.Release();
                }
            });
        }

        private static bool CanShowName(ISession session, Chat chat)
        {
            return chat.Type is not ChatTypeSecret
                && session.Settings.Notifications.ShowName
                && session.Settings.Notifications.GetShowPreview(chat);
        }

        private async Task<string> FormatIncomingMessageAsync(ISession session, Chat chat, Message message)
        {
            if (!CanShowName(session, chat))
            {
                return $"{Strings.AppName}: {Strings.YouHaveNewMessage}";
            }

            string text = session.Settings.Notifications.ShowText
                ? await FormatMessageForSpeechAsync(session, message, includeChatTitle: false)
                : Strings.YouHaveNewMessage;

            return $"{session.ClientService.GetTitle(chat)}: {text}";
        }

        private void OnMessageSent(ISession session, Message msg, long oldMessageId)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (!_active || msg.SchedulingState != null)
                {
                    return;
                }

                _state.ReplaceCursorMessageId(session.Id, msg.ChatId, oldMessageId, msg.Id);

                if (_buffers.TryGetValue((session.Id, msg.ChatId), out var buffer))
                {
                    int idx = buffer.Messages.FindIndex(m => m.Id == oldMessageId || m.Id == msg.Id);
                    if (idx >= 0)
                    {
                        buffer.Messages[idx] = msg;
                    }
                    else if (buffer.InitialLoaded && !buffer.HasMoreNewerHistory)
                    {
                        buffer.Messages.Add(msg);
                    }

                    buffer.Messages.Sort((a, b) => a.Id.CompareTo(b.Id));
                }
            });
        }

        // After a long time offline, TDLib sends no other update for the messages it skipped.
        private void OnChatLastMessage(ISession session, UpdateChatLastMessage update)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (_buffers.TryGetValue((session.Id, update.ChatId), out var buffer)
                    && buffer.Messages.Count > 0
                    && update.LastMessage?.Id > buffer.Messages[^1].Id)
                {
                    buffer.HasMoreNewerHistory = true;
                }
            });
        }

        private void UpdateCachedMessage(ISession session, long chatId, long messageId, Action<Message> update)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (_active && FindCachedMessage(session.Id, chatId, messageId) is Message message)
                {
                    update(message);
                }
            });
        }

        private void OnDeleteMessages(ISession session, UpdateDeleteMessages update)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (!_active || update == null || !update.IsPermanent)
                {
                    return;
                }

                if (!_buffers.TryGetValue((session.Id, update.ChatId), out var buffer))
                {
                    return;
                }

                var previousIds = buffer.Messages.Select(m => m.Id).ToList();
                var deletedSet = new HashSet<long>(update.MessageIds);
                _state.RevalidateCursorAfterDeletion(session.Id, update.ChatId, previousIds, deletedSet);
                buffer.Messages.RemoveAll(m => deletedSet.Contains(m.Id));
            });
        }

        private Message FindCachedMessage(int sessionId, long chatId, long messageId)
        {
            if (messageId == 0)
            {
                return null;
            }

            if (_buffers.TryGetValue((sessionId, chatId), out var buffer))
            {
                return buffer.Messages.FirstOrDefault(m => m.Id == messageId);
            }

            return null;
        }
    }
}
#endif
