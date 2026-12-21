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
using Telegram.Collections;
using Telegram.Common;
using Telegram.Common.Chats;
using Telegram.Common.Recording;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Controls.Chats;
using Telegram.Controls.Messages;
using Telegram.Host;
using Telegram.Native.Calls;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Services.Calls;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.VirtualBuffer.Core;
using Telegram.Views;
using Telegram.Views.Host;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Telegram.VirtualBuffer
{
    internal sealed class VirtualBufferHost : IDisposable
    {
        private sealed class ChatMessageBuffer
        {
            public List<Message> Messages { get; } = new();
            public bool HasMoreOlderHistory { get; set; } = true;
            public bool InitialLoaded { get; set; }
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
                    .Subscribe<UpdateMessageSendSucceeded>(Handle)
                    .Subscribe<UpdateDeleteMessages>(Handle)
                    .Subscribe<UpdateChatAction>(Handle);
            }

            private void Handle(UpdateNewMessage update) => _host.OnNewMessage(Session, update);
            private void Handle(UpdateMessageContent update) => _host.OnMessageContent(Session, update);
            private void Handle(UpdateMessageSendSucceeded update) => _host.OnMessageSendSucceeded(Session, update);
            private void Handle(UpdateDeleteMessages update) => _host.OnDeleteMessages(Session, update);
            private void Handle(UpdateChatAction update) => _host.OnChatAction(Session, update);

            public void Dispose()
            {
                Session.Aggregator.Unsubscribe(this);
            }
        }

        public static VirtualBufferHost Current { get; } = new();

        private readonly VirtualBufferState _state = new();
        private readonly Dictionary<(int SessionId, long ChatId), ChatMessageBuffer> _buffers = new();
        private readonly Dictionary<int, SessionSubscription> _subscriptions = new();
        private readonly SemaphoreSlim _navGate = new(1, 1);

        private DispatcherQueue _dispatcher;
        private GlobalHotkeyManager _hotkeys;
        private PrismSpeechEngine _prism;
        private ChatRecordSession _recordSession;
        private Chat _recordingChat;
        private IClientService _recordingClientService;
        private bool _recordingPending;
        private MediaPlayer _previewPlayer;
        private bool _previewPlaying;
        private QuickComposerWindow _activeComposer;
        private LinkPickerWindow _activeLinkPicker;
        private string _lastSpokenActionText;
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
            });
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

            LifetimeService.Current.SessionsChanged += OnSessionsChanged;

            if (LifetimeService.Current.Shortcuts is ShortcutsService shortcuts)
            {
                await shortcuts.InitializeAsync();
                if (!_active || _disposed || epoch != _activationEpoch)
                {
                    return;
                }

                shortcuts.GlobalBindingsChanged += OnGlobalBindingsChanged;
            }

            EnsureSessionSubscriptions();
            ApplyGlobalHotkeys(announceConflicts: true);
        }

        private void Deactivate()
        {
            if (!_active)
            {
                return;
            }

            _active = false;
            _activationEpoch++;

            LifetimeService.Current.SessionsChanged -= OnSessionsChanged;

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
                Speak(VirtualBufferStrings.HotkeyConflictPrefix + names, isHotkeyReply: true);
            }
        }

        private void OnSessionLockChanged(bool locked)
        {
            _prism?.SetLocked(locked);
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
            if (_hotkeys?.IsSessionLocked == true)
            {
                return VirtualBufferWindowState.Locked;
            }

            var active = WindowContext.Active;
            if (active != null && active.IsForeground)
            {
                return VirtualBufferWindowState.Foreground;
            }

            return VirtualBufferWindowState.Background;
        }

        private bool IsFocusOnMirroredList(bool forChatList)
        {
            var window = WindowContext.Active;
            if (window == null || !window.IsForeground || window.XamlRoot == null)
            {
                return false;
            }

            var focused = FocusManager.GetFocusedElement(window.XamlRoot) as DependencyObject;
            if (focused == null)
            {
                return false;
            }

            if (forChatList)
            {
                return focused is ChatListListViewItem || focused.GetParentOrSelf<ChatListListView>() != null;
            }

            return focused is MessageSelector || focused.GetParentOrSelf<ChatHistoryView>() != null;
        }

        private void SyncFromOpenWindow()
        {
            var window = WindowContext.Active ?? WindowContext.Main;
            if (window == null)
            {
                return;
            }

            var nav = window.GetNavigationService();
            var session = nav?.Session;
            if (session == null)
            {
                return;
            }

            long openChatId = nav.GetChatFromBackStack()?.ChatId ?? 0;
            if (openChatId != 0)
            {
                _state.SyncSelectedChat(session.Id, openChatId);
            }

            if (window.XamlRoot != null && FocusManager.GetFocusedElement(window.XamlRoot) is MessageSelector selector && selector.Message != null)
            {
                _state.SyncFocusedMessage(session.Id, selector.Message.ChatId, selector.Message.Id);
            }
        }

        private SpeechRoute Speak(string text, bool isHotkeyReply, bool forChatList = false, bool suppressIfMirrored = false)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return SpeechRoute.Silent;
            }

            var windowState = GetWindowState();
            bool focusOnMirrored = suppressIfMirrored && IsFocusOnMirroredList(forChatList);
            var route = VirtualBufferRouter.RouteSpeech(windowState, isHotkeyReply, focusOnMirrored);

            switch (route)
            {
                case SpeechRoute.Silent:
                    return route;

                case SpeechRoute.Uia:
                    RaiseUiaNotification(text, isHotkeyReply);
                    return route;

                case SpeechRoute.Prism:
                    _prism?.Speak(text, interrupt: isHotkeyReply);
                    return route;
            }

            return route;
        }

        private static void RaiseUiaNotification(string text, bool interrupt)
        {
            var window = WindowContext.Active ?? WindowContext.Main;
            if (window == null)
            {
                return;
            }

            UIElement target = window.XamlRoot != null
                ? FocusManager.GetFocusedElement(window.XamlRoot) as UIElement ?? window.Content as UIElement
                : window.Content as UIElement;

            if (target != null)
            {
                var peer = FrameworkElementAutomationPeer.FromElement(target)
                    ?? FrameworkElementAutomationPeer.CreatePeerForElement(target);
                peer?.RaiseNotificationEvent(
                    AutomationNotificationKind.Other,
                    interrupt ? AutomationNotificationProcessing.ImportantMostRecent : AutomationNotificationProcessing.All,
                    text,
                    "VirtualBuffer");
            }
        }

        private async void OnHotkeyPressed(ShortcutCommand command)
        {
            if (!_active || _hotkeys?.IsSessionLocked == true)
            {
                return;
            }

            if (LifetimeService.Current.Shortcuts.IsRecording)
            {
                return;
            }

            try
            {
                if (GetWindowState() == VirtualBufferWindowState.Foreground)
                {
                    SyncFromOpenWindow();
                }

                switch (command)
                {
                    case ShortcutCommand.VirtualBufferPrevAccount:
                        await RunSerializedNavAsync(() => HandleStepAccountAsync(-1));
                        break;
                    case ShortcutCommand.VirtualBufferNextAccount:
                        await RunSerializedNavAsync(() => HandleStepAccountAsync(1));
                        break;

                    case ShortcutCommand.VirtualBufferPrevChat:
                        await RunSerializedNavAsync(() => HandleChatNavAsync(delta: -1, edge: 0));
                        break;
                    case ShortcutCommand.VirtualBufferNextChat:
                        await RunSerializedNavAsync(() => HandleChatNavAsync(delta: 1, edge: 0));
                        break;
                    case ShortcutCommand.VirtualBufferFirstChat:
                        await RunSerializedNavAsync(() => HandleChatNavAsync(delta: 0, edge: -1));
                        break;
                    case ShortcutCommand.VirtualBufferLastChat:
                        await RunSerializedNavAsync(() => HandleChatNavAsync(delta: 0, edge: 1));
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
                        HandleQuickCompose(reply: false);
                        break;
                    case ShortcutCommand.VirtualBufferQuickReply:
                        HandleQuickCompose(reply: true);
                        break;
                    case ShortcutCommand.VirtualBufferOpenLink:
                        HandleOpenLink();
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
                        await HandleSendRecordingAsync();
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

        private async Task HandleStepAccountAsync(int delta)
        {
            EnsureSessionSubscriptions();
            var sessions = LifetimeService.Current.Items;
            var ids = sessions.Select(x => x.Id).ToList();
            var nav = _state.StepAccount(ids, delta);

            if (nav.Status == VirtualBufferNavStatus.Unavailable)
            {
                Speak(VirtualBufferStrings.OnlyOneAccount, isHotkeyReply: true);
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
                : string.Format(VirtualBufferStrings.AccountFallbackFormat, target.Id);

            var chats = await clientService.GetChatListAsync(new ChatListMain(), 0, 200);
            int chatCount = chats?.ChatIds?.Count ?? 0;

            string prefix = nav.Status switch
            {
                VirtualBufferNavStatus.BoundaryTop => VirtualBufferStrings.TopPrefix,
                VirtualBufferNavStatus.BoundaryBottom => VirtualBufferStrings.BottomPrefix,
                _ => string.Empty
            };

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
                    currentChatText = ". " + ChatCell.UpdateAutomation(clientService, chat, chat.LastMessage, new ChatListMain());
                }
            }

            Speak(string.Format(VirtualBufferStrings.AccountChatsFormat, prefix, accountName, chatCount, currentChatText), isHotkeyReply: true, forChatList: true);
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
                Speak(VirtualBufferStrings.NoChats, isHotkeyReply: true, forChatList: true);
                return;
            }

            if (GetWindowState() == VirtualBufferWindowState.Foreground)
            {
                var windowNav = WindowContext.Active?.GetNavigationService();
                if (windowNav != null && windowNav.Session.Id == session.Id)
                {
                    windowNav.NavigateToChat(nav.Value);
                }
            }

            if (!clientService.TryGetChat(nav.Value, out Chat chat))
            {
                return;
            }

            string text = ChatCell.UpdateAutomation(clientService, chat, chat.LastMessage, new ChatListMain());
            string prefix = nav.Status switch
            {
                VirtualBufferNavStatus.BoundaryTop => VirtualBufferStrings.TopPrefix,
                VirtualBufferNavStatus.BoundaryBottom => VirtualBufferStrings.BottomPrefix,
                _ => string.Empty
            };

            Speak(prefix + text, isHotkeyReply: true, forChatList: true);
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
                var chats = await session.ClientService.GetChatListAsync(new ChatListMain(), 0, 1);
                if (chats?.ChatIds?.Count > 0)
                {
                    _state.SyncSelectedChat(session.Id, chats.ChatIds[0]);
                    chatId = chats.ChatIds[0];
                }
            }

            if (chatId == 0)
            {
                Speak(VirtualBufferStrings.NoChatSelected, isHotkeyReply: true);
                return;
            }

            var buffer = await EnsureInitialMessagesAsync(session, chatId);
            var ids = buffer.Messages.Select(m => m.Id).ToList();

            VirtualBufferNavResult<long> nav = edge switch
            {
                < 0 => _state.FirstMessage(chatId, ids, buffer.HasMoreOlderHistory),
                > 0 => _state.LastMessage(chatId, ids),
                _ => _state.StepMessage(chatId, ids, delta, buffer.HasMoreOlderHistory)
            };

            if (nav.Status == VirtualBufferNavStatus.NeedOlderHistory)
            {
                if (edge < 0)
                {
                    const int maxPages = 20;
                    for (int i = 0; i < maxPages && buffer.HasMoreOlderHistory; i++)
                    {
                        if (!await LoadOlderHistoryAsync(session, chatId, buffer))
                        {
                            break;
                        }
                    }

                    ids = buffer.Messages.Select(m => m.Id).ToList();
                    nav = _state.FirstMessage(chatId, ids, hasMoreOlderHistory: false);
                }
                else
                {
                    bool loadedMore = await LoadOlderHistoryAsync(session, chatId, buffer);
                    ids = buffer.Messages.Select(m => m.Id).ToList();
                    nav = _state.StepMessage(chatId, ids, delta, loadedMore && buffer.HasMoreOlderHistory);
                }
            }

            if (nav.Status == VirtualBufferNavStatus.Empty)
            {
                Speak(VirtualBufferStrings.NoMessages, isHotkeyReply: true);
                return;
            }

            var message = buffer.Messages.FirstOrDefault(m => m.Id == nav.Value);
            if (message == null)
            {
                return;
            }

            session.ClientService.ViewMessages(chatId, null, new long[] { message.Id }, new MessageSourceChatHistory(), forceRead: true);

            string summary = FormatMessageForSpeech(session.ClientService, message);
            string prefix = nav.Status switch
            {
                VirtualBufferNavStatus.BoundaryTop => VirtualBufferStrings.TopPrefix,
                VirtualBufferNavStatus.BoundaryBottom => VirtualBufferStrings.BottomPrefix,
                _ => string.Empty
            };

            Speak(prefix + summary, isHotkeyReply: true, forChatList: false);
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

                buffer.InitialLoaded = true;
            }

            return buffer;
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

            var response = await session.ClientService.SendAsync(new GetChatHistory(chatId, oldestId, 0, 50, false));
            if (response is Messages result && result.MessagesValue.Count > 0)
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

        private static string FormatMessageForSpeech(IClientService clientService, Message message)
        {
            var chat = clientService.GetChat(message.ChatId);
            var wrapper = new MessageWithOwner(clientService, message, chat);
            string summary = Automation.GetSummaryWithName(wrapper, details: true);
            if (!string.IsNullOrWhiteSpace(summary))
            {
                return summary;
            }

            return Automation.GetDescription(clientService, message) ?? string.Empty;
        }

        private static ElementTheme GetCurrentTheme()
        {
            if ((WindowContext.Active ?? WindowContext.Main)?.Content is FrameworkElement fe)
            {
                return fe.ActualTheme;
            }

            return ElementTheme.Default;
        }

        private void HandleQuickCompose(bool reply)
        {
            if (_activeComposer != null)
            {
                _activeComposer.FocusExisting();
                return;
            }

            var session = GetActiveSession();
            if (session == null || _state.SelectedChatId == 0)
            {
                Speak(VirtualBufferStrings.NoChatSelected, isHotkeyReply: true);
                return;
            }

            long chatId = _state.SelectedChatId;
            string chatTitle = session.ClientService.TryGetChat(chatId, out Chat chat)
                ? session.ClientService.GetTitle(chat)
                : VirtualBufferStrings.Title;

            long replyToId = 0;
            string replyPreview = null;
            if (reply)
            {
                replyToId = _state.GetCursorMessageId(chatId);
                var msg = FindCachedMessage(session.Id, chatId, replyToId);
                if (msg != null)
                {
                    replyPreview = FormatMessageForSpeech(session.ClientService, msg);
                }
            }

            IntPtr previousHwnd = _hotkeys?.CaptureCurrentForeground() ?? IntPtr.Zero;

            var composer = new QuickComposerWindow(
                session.ClientService,
                session.Settings,
                chatId,
                chatTitle,
                replyToId,
                replyPreview,
                GetCurrentTheme(),
                () =>
                {
                    _activeComposer = null;
                    GlobalHotkeyManager.RestoreForeground(previousHwnd);
                },
                error => Speak(error, isHotkeyReply: true));

            _activeComposer = composer;
            composer.Show();
        }

        private void HandleOpenLink()
        {
            if (_activeLinkPicker != null)
            {
                _activeLinkPicker.FocusExisting();
                return;
            }

            var session = GetActiveSession();
            if (session == null || _state.SelectedChatId == 0)
            {
                Speak(VirtualBufferStrings.NoChatSelected, isHotkeyReply: true);
                return;
            }

            long chatId = _state.SelectedChatId;
            long cursorId = _state.GetCursorMessageId(chatId);
            var message = FindCachedMessage(session.Id, chatId, cursorId);
            var formatted = message?.GetCaption();

            var rawEntities = new List<RawLinkEntity>();
            if (formatted?.Entities != null)
            {
                foreach (var entity in formatted.Entities)
                {
                    switch (entity.Type)
                    {
                        case TextEntityTypeUrl:
                            rawEntities.Add(new RawLinkEntity(ExtractedLinkKind.Url, entity.Offset, entity.Length, null));
                            break;
                        case TextEntityTypeTextUrl textUrl:
                            rawEntities.Add(new RawLinkEntity(ExtractedLinkKind.TextUrl, entity.Offset, entity.Length, textUrl.Url));
                            break;
                        case TextEntityTypeEmailAddress:
                            rawEntities.Add(new RawLinkEntity(ExtractedLinkKind.Email, entity.Offset, entity.Length, null));
                            break;
                    }
                }
            }

            var links = LinkExtractor.Extract(formatted?.Text, rawEntities);
            if (links.Count == 0)
            {
                Speak(VirtualBufferStrings.NoLinks, isHotkeyReply: true);
                return;
            }

            if (links.Count == 1)
            {
                OpenExtractedLink(session, links[0]);
                return;
            }

            IntPtr previousHwnd = _hotkeys?.CaptureCurrentForeground() ?? IntPtr.Zero;
            var picker = new LinkPickerWindow(
                links,
                GetCurrentTheme(),
                link => OpenExtractedLink(session, link),
                () =>
                {
                    _activeLinkPicker = null;
                    GlobalHotkeyManager.RestoreForeground(previousHwnd);
                });
            _activeLinkPicker = picker;
            picker.Show();
        }

        private static void OpenExtractedLink(ISession session, ExtractedLink link)
        {
            var navigation = (WindowContext.Active ?? WindowContext.Main)?.GetNavigationService();
            if (navigation != null && navigation.Session.Id == session.Id)
            {
                if (Uri.TryCreate(link.TargetUrl, UriKind.Absolute, out Uri uri) && MessageHelper.IsTelegramUrl(uri))
                {
                    MessageHelper.OpenTelegramUrl(session.ClientService, navigation, uri);
                }
                else
                {
                    MessageHelper.OpenUrl(session.ClientService, navigation, link.TargetUrl);
                }
                return;
            }

            if (Uri.TryCreate(link.TargetUrl, UriKind.Absolute, out Uri externalUri))
            {
                _ = Windows.System.Launcher.LaunchUriAsync(externalUri);
            }
        }

        private async Task HandlePlayPauseAsync()
        {
            if (_recordSession?.IsRecording == true)
            {
                if (!_recordSession.IsPaused)
                {
                    await _recordSession.TogglePauseAsync();
                    StartPreviewPlayback();
                    Speak(VirtualBufferStrings.PlaybackPlaying, isHotkeyReply: true);
                }
                else if (_previewPlaying)
                {
                    _previewPlayer?.Pause();
                    _previewPlaying = false;
                    Speak(VirtualBufferStrings.PlaybackPaused, isHotkeyReply: true);
                }
                else
                {
                    StartPreviewPlayback();
                    Speak(VirtualBufferStrings.PlaybackPlaying, isHotkeyReply: true);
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
                        Speak(VirtualBufferStrings.PlaybackPaused, isHotkeyReply: true);
                    }
                    else
                    {
                        playback.Play();
                        Speak(VirtualBufferStrings.PlaybackPlaying, isHotkeyReply: true);
                    }
                    return;
                }

                var file = message.Content switch
                {
                    MessageVoiceNote voice => voice.VoiceNote.Voice,
                    MessageAudio audio => audio.Audio.AudioValue,
                    _ => null
                };

                if (file != null && !file.Local.IsDownloadingCompleted && !file.Local.IsDownloadingActive)
                {
                    session.ClientService.DownloadFile(file.Id, 32);
                }

                var chat = session.ClientService.GetChat(chatId);
                var wrapper = new MessageWithOwner(session.ClientService, message, chat);
                playback.Play((WindowContext.Active ?? WindowContext.Main)?.XamlRoot, wrapper);
                Speak(VirtualBufferStrings.PlaybackPlaying, isHotkeyReply: true);
                return;
            }

            if (playback.CurrentItem != null)
            {
                if (playback.IsPlaying)
                {
                    playback.Pause();
                    Speak(VirtualBufferStrings.PlaybackPaused, isHotkeyReply: true);
                }
                else
                {
                    playback.Play();
                    Speak(VirtualBufferStrings.PlaybackPlaying, isHotkeyReply: true);
                }
                return;
            }

            Speak(VirtualBufferStrings.NothingToPlay, isHotkeyReply: true);
        }

        private void StartPreviewPlayback()
        {
            string path = _recordSession?.CurrentRecordingFilePath;
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            _previewPlayer ??= new MediaPlayer();
            _previewPlayer.Source = MediaSource.CreateFromUri(new Uri(path));
            _previewPlayer.Play();
            _previewPlaying = true;
        }

        private void StopPreviewPlayer()
        {
            _previewPlaying = false;
            if (_previewPlayer != null)
            {
                _previewPlayer.Pause();
                _previewPlayer.Dispose();
                _previewPlayer = null;
            }
        }

        private void HandleCycleSpeed()
        {
            var playback = LifetimeService.Current.Playback;
            double next = VirtualBufferRouter.CyclePlaybackSpeed(playback.PlaybackSpeed);
            playback.PlaybackSpeed = next;
            Speak(string.Format(VirtualBufferStrings.PlaybackSpeedFormat, next), isHotkeyReply: true);
        }

        private async Task HandleRecordPauseResumeAsync()
        {
            if (LifetimeService.Current.Voip.ActiveCall != null)
            {
                Speak(VirtualBufferStrings.RecordingBlockedByCall, isHotkeyReply: true);
                return;
            }

            if (_recordingPending)
            {
                return;
            }

            var session = GetActiveSession();
            if (session == null || _state.SelectedChatId == 0 || !session.ClientService.TryGetChat(_state.SelectedChatId, out Chat chat))
            {
                Speak(VirtualBufferStrings.NoChatSelected, isHotkeyReply: true);
                return;
            }

            if (_recordSession == null || !_recordSession.IsRecording)
            {
                StopPreviewPlayer();
                LifetimeService.Current.Playback.Pause();
                CleanupRecordSession(cancel: false);

                var recordSession = new ChatRecordSession();
                recordSession.RecordingStarting += OnRecordSessionStarting;
                recordSession.RecordingStopped += OnRecordSessionStopped;

                _recordSession = recordSession;
                _recordingChat = chat;
                _recordingClientService = session.ClientService;
                _recordingPending = true;
                recordSession.StartVoiceHeadless(session.ClientService, chat);
                return;
            }

            StopPreviewPlayer();
            await _recordSession.TogglePauseAsync();
            Speak(_recordSession.IsPaused ? VirtualBufferStrings.RecordingPaused : VirtualBufferStrings.RecordingResumed, isHotkeyReply: true);
        }

        private void OnRecordSessionStarting(object sender, EventArgs e)
        {
            if (sender != _recordSession)
            {
                return;
            }

            _recordingPending = false;
            Speak(VirtualBufferStrings.RecordingStarted, isHotkeyReply: true);
        }

        private void OnRecordSessionStopped(object sender, EventArgs e)
        {
            if (sender != _recordSession)
            {
                return;
            }

            bool failedToStart = _recordingPending;
            CleanupRecordSession(cancel: false);
            if (failedToStart)
            {
                Speak(VirtualBufferStrings.RecordingFailed, isHotkeyReply: true);
            }
        }

        private void CleanupRecordSession(bool cancel)
        {
            var session = _recordSession;
            _recordSession = null;
            _recordingChat = null;
            _recordingClientService = null;
            _recordingPending = false;

            if (session != null)
            {
                session.RecordingStarting -= OnRecordSessionStarting;
                session.RecordingStopped -= OnRecordSessionStopped;
                if (cancel && session.IsRecording)
                {
                    session.Cancel();
                }
            }
        }

        private async Task HandleSendRecordingAsync()
        {
            if (_recordSession == null || !_recordSession.IsRecording || _recordingChat == null || _recordingClientService == null)
            {
                Speak(VirtualBufferStrings.NotRecording, isHotkeyReply: true);
                return;
            }

            StopPreviewPlayer();
            var session = _recordSession;
            var clientService = _recordingClientService;
            var chat = _recordingChat;
            CleanupRecordSession(cancel: false);

            bool sent = await session.CompleteHeadlessAsync(clientService, chat);
            if (sent)
            {
                SoundEffects.Play(SoundEffect.Sent);
                Speak(VirtualBufferStrings.RecordingSent, isHotkeyReply: true);
            }
            else
            {
                Speak(VirtualBufferStrings.MessageNotSent, isHotkeyReply: true);
            }
        }

        private void HandleDiscardRecording()
        {
            if (_recordSession == null || (!_recordSession.IsRecording && !_recordingPending))
            {
                Speak(VirtualBufferStrings.NotRecording, isHotkeyReply: true);
                return;
            }

            StopPreviewPlayer();
            CleanupRecordSession(cancel: true);
            Speak(VirtualBufferStrings.RecordingDiscarded, isHotkeyReply: true);
        }

        private void HandleAcceptCall()
        {
            var activeCall = LifetimeService.Current.Voip.ActiveCall;
            if (activeCall is VoipCall { State: CallStatePending, IsOutgoing: false } call)
            {
                call.Accept(false);
                Speak(VirtualBufferStrings.CallAccepted, isHotkeyReply: true);
            }
            else
            {
                Speak(VirtualBufferStrings.NoActiveCall, isHotkeyReply: true);
            }
        }

        private void HandleHangUpCall()
        {
            var activeCall = LifetimeService.Current.Voip.ActiveCall;
            if (activeCall == null)
            {
                Speak(VirtualBufferStrings.NoActiveCall, isHotkeyReply: true);
                return;
            }

            activeCall.Discard();
            Speak(VirtualBufferStrings.CallEnded, isHotkeyReply: true);
        }

        private void HandleMuteCall()
        {
            var activeCall = LifetimeService.Current.Voip.ActiveCall;
            if (activeCall is VoipCall call)
            {
                bool muted = call.AudioState != VoipAudioState.Muted;
                call.AudioState = muted ? VoipAudioState.Muted : VoipAudioState.Active;
                Speak(muted ? VirtualBufferStrings.CallMuted : VirtualBufferStrings.CallUnmuted, isHotkeyReply: true);
            }
            else if (activeCall is VoipGroupCall groupCall)
            {
                bool muted = !groupCall.IsMuted;
                groupCall.IsMuted = muted;
                Speak(muted ? VirtualBufferStrings.CallMuted : VirtualBufferStrings.CallUnmuted, isHotkeyReply: true);
            }
            else
            {
                Speak(VirtualBufferStrings.NoActiveCall, isHotkeyReply: true);
            }
        }

        private async Task HandleShowWindowAsync()
        {
            var active = WindowContext.Active;
            if (active != null && active.IsForeground)
            {
                if (SystemTray.IsShowing())
                {
                    await active.ConsolidateAsync();
                }
                else
                {
                    Win32.ShowWindow((IntPtr)active.Handle, VirtualBufferWin32.SW_MINIMIZE);
                }
                return;
            }

            if (WindowContext.Main != null)
            {
                Win32.ShowWindow((IntPtr)WindowContext.Main.Handle, VirtualBufferWin32.SW_RESTORE);
                await WindowContext.SwitchToMainAsync();
            }
            else
            {
                BootStrapper.Current.ActivateFromNotifyIcon();
            }

            var main = WindowContext.Main ?? WindowContext.Active;
            if (main == null)
            {
                return;
            }

            long chatId = _state.SelectedChatId;
            if (chatId != 0)
            {
                var nav = main.GetNavigationService();
                if (nav?.GetChatFromBackStack()?.ChatId != chatId)
                {
                    nav?.NavigateToChat(chatId);
                }
            }

            if (main.Content is DependencyObject root && !IsFocusOnMirroredList(forChatList: false))
            {
                var history = FindDescendant<ChatHistoryView>(root);
                history?.Focus(FocusState.Programmatic);
            }
        }

        private void HandleCycleNotificationMode()
        {
            var next = VirtualBufferRouter.CycleSpeechMode(AppSettings.VirtualBufferSpeechMode);
            AppSettings.VirtualBufferSpeechMode = next;

            string label = next switch
            {
                VirtualBufferSpeechMode.All => VirtualBufferStrings.SpeechModeAll,
                VirtualBufferSpeechMode.MentionsRepliesAndPrivate => VirtualBufferStrings.SpeechModeMentionsRepliesPrivate,
                _ => VirtualBufferStrings.SpeechModeMuted
            };

            Speak(label, isHotkeyReply: true);
        }

        private void OnNewMessage(ISession session, UpdateNewMessage update)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (!_active || update?.Message == null)
                {
                    return;
                }

                var msg = update.Message;
                var buffer = GetOrCreateBuffer(session.Id, msg.ChatId);
                if (buffer.InitialLoaded)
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

                if (!session.ClientService.TryGetChat(msg.ChatId, out Chat chat))
                {
                    return;
                }

                bool isMuted = session.ClientService.Notifications.IsMuted(chat);
                bool isPrivate = chat.Type is ChatTypePrivate or ChatTypeSecret;
                bool isMentionOrReply = msg.ContainsUnreadMention;

                if (!VirtualBufferRouter.ShouldAnnounceIncoming(AppSettings.VirtualBufferSpeechMode, isMuted, isPrivate, isMentionOrReply))
                {
                    return;
                }

                if (GetWindowState() == VirtualBufferWindowState.Locked)
                {
                    return;
                }

                string chatTitle = session.ClientService.GetTitle(chat);
                string summary = FormatMessageForSpeech(session.ClientService, msg);
                string announcement = string.IsNullOrEmpty(chatTitle) ? summary : $"{chatTitle}: {summary}";
                var route = Speak(announcement, isHotkeyReply: false);
                if (route == SpeechRoute.Prism && !AppSettings.VirtualBufferShowToasts)
                {
                    SoundEffects.Play(SoundEffect.Received);
                }
            });
        }

        private void OnMessageSendSucceeded(ISession session, UpdateMessageSendSucceeded update)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (!_active || update?.Message == null)
                {
                    return;
                }

                var msg = update.Message;
                _state.ReplaceCursorMessageId(session.Id, msg.ChatId, update.OldMessageId, msg.Id);

                if (_buffers.TryGetValue((session.Id, msg.ChatId), out var buffer))
                {
                    int idx = buffer.Messages.FindIndex(m => m.Id == update.OldMessageId || m.Id == msg.Id);
                    if (idx >= 0)
                    {
                        buffer.Messages[idx] = msg;
                    }
                    else if (buffer.InitialLoaded)
                    {
                        buffer.Messages.Add(msg);
                    }

                    buffer.Messages.Sort((a, b) => a.Id.CompareTo(b.Id));
                }
            });
        }

        private void OnMessageContent(ISession session, UpdateMessageContent update)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (!_active || update == null)
                {
                    return;
                }

                if (_buffers.TryGetValue((session.Id, update.ChatId), out var buffer))
                {
                    var message = buffer.Messages.FirstOrDefault(m => m.Id == update.MessageId);
                    if (message != null)
                    {
                        message.Content = update.NewContent;
                    }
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

        private void OnChatAction(ISession session, UpdateChatAction update)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (!_active || !AppSettings.VirtualBufferSpeakChatActions || update == null)
                {
                    return;
                }

                if (session.Id != _state.ActiveSessionId || update.ChatId != _state.SelectedChatId)
                {
                    return;
                }

                if (update.Action is ChatActionCancel)
                {
                    _lastSpokenActionText = null;
                    return;
                }

                if (!session.ClientService.TryGetChat(update.ChatId, out Chat chat))
                {
                    return;
                }

                if (session.ClientService.Notifications.IsMuted(chat))
                {
                    return;
                }

                var actions = session.ClientService.GetChatActions(update.ChatId);
                if (actions == null || actions.Count == 0)
                {
                    return;
                }

                string text = InputChatActionManager.GetTypingString(chat.Type, actions, session.ClientService, out _);
                if (!string.IsNullOrWhiteSpace(text) && !string.Equals(text, _lastSpokenActionText, StringComparison.Ordinal))
                {
                    _lastSpokenActionText = text;
                    Speak(text, isHotkeyReply: false);
                }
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

        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T match)
            {
                return match;
            }

            int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindDescendant<T>(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i));
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }
    }
}
#endif
