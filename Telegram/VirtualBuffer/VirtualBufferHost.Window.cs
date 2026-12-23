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
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Media;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Chats;
using Telegram.Controls.Messages;
using Telegram.Converters;
using Telegram.Host;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.VirtualBuffer.Core;
using Telegram.Views;
using Telegram.Views.Host;
using Windows.UI.Xaml.Input;

namespace Telegram.VirtualBuffer
{
    internal sealed partial class VirtualBufferHost
    {
        private readonly record struct WindowPosition(int SessionId, long ChatId, long MessageId);

        private WindowPosition _notFollowedFrom;
        private WindowPosition _lateOpen;

        // Where the main window was when the buffer moved on without it.
        private WindowPosition? _leftBehindAt;

        public void OnWindowActivated(WindowContext window, bool active)
        {
            if (_leftBehindAt != null && active && window == WindowContext.Main)
            {
                // The window only becomes WindowContext.Active after this event.
                _dispatcher?.TryEnqueue(() => TryCatchUp());
            }
        }

        // True while the main window has yet to go to where the buffer moved without it.
        private bool TryCatchUp()
        {
            var window = WindowContext.Active;
            if (_leftBehindAt is not { } left || window == null || window != WindowContext.Main)
            {
                return false;
            }

            // Something else, such as a notification, has opened a chat or an account since.
            var position = GetWindowPosition(window);
            if (GetActiveSession() is not { } session
                || position.ChatId != left.ChatId
                || (position.SessionId != 0 && position.SessionId != session.Id))
            {
                _leftBehindAt = null;
                return false;
            }

            if (GetWindowToFollow(session) == window)
            {
                _leftBehindAt = null;

                // Focus outside the messages is left alone: the user may be in the middle of typing.
                if (position.ChatId == _state.SelectedChatId
                    && (position.MessageId == 0 || position.MessageId == _state.GetCursorMessageId(position.ChatId)))
                {
                    return false;
                }

                _ = RunSerializedNavAsync(() => FollowBufferAsync(session, window));
            }

            return true;
        }

        private void OnGotFocus(object sender, FocusManagerGotFocusEventArgs e)
        {
            _notFollowedFrom = default;

            // While a step is still being followed, the window is behind the buffer.
            if (_navGate.CurrentCount > 0 && GetWindowState() != VirtualBufferWindowState.Locked && !TryFinishLateOpen(e.NewFocusedElement))
            {
                SyncFromOpenWindow();
            }
        }

        // A chat that was slow to load focuses the message it was opened at, but the buffer may have moved on.
        private bool TryFinishLateOpen(DependencyObject focused)
        {
            if (_lateOpen == default)
            {
                return false;
            }

            while (focused is UIElement and not ChatHistoryViewItem)
            {
                focused = VisualTreeHelper.GetParent(focused);
            }

            if (focused is not ChatHistoryViewItem)
            {
                return false;
            }

            var position = GetWindowPosition(WindowContext.Active);

            var opened = position with { MessageId = 0 } == _lateOpen;
            _lateOpen = default;

            if (!opened
                || GetActiveSession() is not { } session
                || session.Id != position.SessionId
                || _state.SelectedChatId != position.ChatId
                || _state.GetCursorMessageId(position.ChatId) == 0)
            {
                return false;
            }

            _ = RunSerializedNavAsync(() => FollowMessageAsync(session, position.ChatId, _state.GetCursorMessageId(position.ChatId)));
            return true;
        }

        private void SyncFromOpenWindow()
        {
            try
            {
                if (TryCatchUp())
                {
                    return;
                }

                var position = GetWindowPosition(WindowContext.Active);
                if (position.ChatId == 0 || position == _notFollowedFrom)
                {
                    return;
                }

                _notFollowedFrom = default;
                _leftBehindAt = null;
                NoteFocusedDivider(WindowContext.Active, position);
                _state.SyncOpenChat(position.SessionId, position.ChatId, position.MessageId);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        private void NoteFocusedDivider(WindowContext window, WindowPosition position)
        {
            if (position.MessageId < 0 && window.GetNavigationService().Frame?.Content is ChatPage { ViewModel: { } viewModel })
            {
                var below = viewModel.Items
                    .SkipWhile(x => GetTimelineId(x) != position.MessageId)
                    .FirstOrDefault(x => x.Id > 0);
                GetOrCreateBuffer(position.SessionId, position.ChatId).FocusedDivider = (position.MessageId, below?.Id ?? 0);
            }
        }

        // Dates have no message of their own, so history is loaded around the first message below them.
        private long GetMessageToLoad(int sessionId, long chatId, long timelineId)
        {
            if (timelineId >= 0)
            {
                return timelineId;
            }

            var buffer = GetOrCreateBuffer(sessionId, chatId);
            return buffer.FocusedDivider.DividerId == timelineId
                ? buffer.FocusedDivider.MessageBelowId
                : buffer.Messages.Find(x => GetDateDividerId(Formatter.ToLocalTime(x.Date).Date) == timelineId)?.Id ?? 0;
        }

        private static long GetTimelineId(MessageWithOwner message)
        {
            return message.Content is MessageHeaderDate headerDate
                ? GetDateDividerId(Formatter.ToLocalTime(headerDate.Date).Date)
                : message.Id;
        }

        private static WindowPosition GetWindowPosition(WindowContext window)
        {
            var nav = window?.GetNavigationService();
            if (nav?.Session == null)
            {
                return default;
            }

            long chatId = nav.GetChatFromBackStack()?.ChatId ?? 0;
            long messageId = 0;

            if (window.XamlRoot != null
                && TryGetFocusedMessage(FocusManager.GetFocusedElement(window.XamlRoot) as DependencyObject, out long focusedChatId, out long focusedId)
                && focusedChatId == chatId)
            {
                messageId = focusedId;
            }
            else if (GetMainPage(window)?.ViewModel is { Topics.Chat: Chat forum } main && main.Chats.SelectedItem == forum.Id)
            {
                // A forum showing its topics is selected while another chat's page stays open.
                chatId = forum.Id;
            }

            return new WindowPosition(nav.Session.Id, chatId, messageId);
        }

        private static MainPage GetMainPage(WindowContext window)
        {
            return window.RootNavigationService?.Frame?.Content as MainPage;
        }

        private static void OpenChat(WindowContext window, Chat chat)
        {
            var page = GetMainPage(window);
            if (page == null)
            {
                window.GetNavigationService().NavigateToChat(chat, force: false, clearBackStack: true);
            }
            else if (page.ViewModel.Topics.Chat?.Id != chat.Id)
            {
                // Navigating to a forum that already shows its topics would hide them.
                page.Navigate(chat, false);
            }
        }

        private WindowContext GetWindowToFollow(ISession session)
        {
            var window = WindowContext.Active;
            return GetWindowState() == VirtualBufferWindowState.Foreground
                && window.XamlRoot != null
                && window.GetNavigationService()?.Session?.Id == session.Id
                && !VisualTreeHelper.GetOpenPopupsForXamlRoot(window.XamlRoot).Any(x => x.Child is ModalPopup or OverlayWindow)
                ? window
                : null;
        }

        // Returns the name of what got focus, when the chat had to be opened.
        private async Task<string> FollowChatAsync(ISession session, Chat chat)
        {
            var window = GetWindowToFollow(session);
            if (window == null)
            {
                _notFollowedFrom = GetWindowPosition(WindowContext.Active);
                _leftBehindAt = GetWindowPosition(WindowContext.Main);
                return null;
            }

            string focused = null;
            var navigation = window.GetNavigationService();
            if (GetWindowPosition(window).ChatId != chat.Id || navigation.Frame?.Content is not ChatPage)
            {
                var before = FocusManagerEx.TryGetFocusedElement(window.XamlRoot);
                OpenChat(window, chat);
                await Task.WhenAny(VisualUtilities.WaitForCompositionRenderedAsync(), Task.Delay(500));

                // The message list reuses its items, so the same element can now be a message of this chat.
                long focusedId = 0;
                if (FocusManagerEx.TryGetFocusedElement(window.XamlRoot) is UIElement element
                    && (TryGetFocusedMessage(element, out long focusedChatId, out focusedId) ? focusedChatId == chat.Id : element != before))
                {
                    focused = focusedId > 0 && await SendWithTimeoutAsync(session.ClientService, new GetMessageLocally(chat.Id, focusedId), 500) is Message message
                        ? await FormatMessageForSpeechAsync(session, message, includeChatTitle: false)
                        : FrameworkElementAutomationPeer.CreatePeerForElement(element)?.GetName();
                }
            }

            var position = GetWindowPosition(window);
            if (position.ChatId == chat.Id)
            {
                _notFollowedFrom = default;
                NoteFocusedDivider(window, position);
                _state.SyncFocusedMessage(position.SessionId, position.ChatId, position.MessageId);
            }
            else
            {
                _notFollowedFrom = position;
            }

            return focused;
        }

        // True when focus moved to the message, which the screen reader then reads by itself.
        private async Task<bool> FollowMessageAsync(ISession session, long chatId, long messageId)
        {
            var target = new WindowPosition(session.Id, chatId, messageId);
            var window = GetWindowToFollow(session);
            var before = GetWindowPosition(window ?? WindowContext.Active);

            if (window == null)
            {
                _leftBehindAt = GetWindowPosition(WindowContext.Main);
            }

            long loadId = GetMessageToLoad(session.Id, chatId, messageId);

            if (window != null
                && loadId > 0
                && before != target
                && window.GetNavigationService().Frame?.Content is ChatPage { ViewModel: { Type: DialogType.History, TopicId: null } viewModel }
                && viewModel.ChatId == chatId)
            {
                var key = viewModel.GetKey(chatId, loadId);
                bool loaded = viewModel.Items.TryGetValue(key, out MessageViewModel item);
                if (!loaded)
                {
                    await viewModel.LoadMessageSliceAsync(null, loadId, disableAnimation: true);
                    viewModel.Items.TryGetValue(key, out item);
                }

                // An album is one item that carries the id of its first message. Loading focuses it
                // whichever of its messages was asked for, so that has to be waited for.
                if (item != null && (item.Id == messageId || !loaded) && viewModel.HistoryField is { } history)
                {
                    var scrolled = new TaskCompletionSource<bool>();
                    history.ScrollToItem(item, VerticalAlignment.Center, new MessageBubbleHighlightOptions(highlight: false), disableAnimation: true, tsc: scrolled);
                    await Task.WhenAny(scrolled.Task, Task.Delay(1000));
                }

                if (messageId < 0)
                {
                    await FocusDividerAsync(viewModel, messageId);
                }
            }

            var after = GetWindowPosition(window ?? WindowContext.Active);
            _notFollowedFrom = after == target ? default : after;
            if (after == target)
            {
                _lateOpen = default;
            }

            return after == target && before != target;
        }

        // ScrollToItem only finds items that have a message id.
        private static async Task FocusDividerAsync(DialogViewModel viewModel, long dividerId)
        {
            // The first date of a chat is only added once loading the messages above it finds none.
            MessageViewModel divider = null;
            for (int i = 0; i < 20 && (divider = viewModel.Items.FirstOrDefault(x => GetTimelineId(x) == dividerId)) == null; i++)
            {
                await Task.Delay(50);
            }

            var history = viewModel.HistoryField;
            if (history == null || divider == null)
            {
                return;
            }

            if (history.ContainerFromItem(divider) == null)
            {
                history.ScrollIntoView(divider);
                await Task.WhenAny(VisualUtilities.WaitForCompositionRenderedAsync(), Task.Delay(500));
            }

            (history.ContainerFromItem(divider) as ChatHistoryViewItem)?.Focus(FocusState.Keyboard);
        }

        private static bool TryGetFocusedMessage(DependencyObject element, out long chatId, out long messageId)
        {
            var current = element;
            while (current != null)
            {
                if (current is MessageSelector { Message: MessageWithOwner selectorMsg })
                {
                    chatId = selectorMsg.ChatId;
                    messageId = selectorMsg.Id;
                    return true;
                }

                // Dates and the unread marker.
                var header = current as MessageService ?? (current as ChatHistoryViewItem)?.ContentTemplateRoot as MessageService;
                if (header?.Message is { Id: 0 } headerMsg)
                {
                    chatId = headerMsg.ChatId;
                    messageId = GetTimelineId(headerMsg);
                    return messageId != 0;
                }

                if (current is ChatHistoryViewItem item)
                {
                    if (item.ContentTemplateRoot is MessageSelector { Message: MessageWithOwner rootMsg })
                    {
                        chatId = rootMsg.ChatId;
                        messageId = rootMsg.Id;
                        return true;
                    }

                    if (item.Content is MessageWithOwner contentMsg)
                    {
                        chatId = contentMsg.ChatId;
                        messageId = GetTimelineId(contentMsg);
                        return messageId != 0;
                    }
                }

                if (current is not UIElement)
                {
                    break;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            chatId = 0;
            messageId = 0;
            return false;
        }

        private async Task HandleShowWindowAsync()
        {
            _lateOpen = default;
            _leftBehindAt = null;

            if (WindowContext.Main is { } main && Win32.GetForegroundWindow() == (IntPtr)main.Handle)
            {
                if (SystemTray.IsShowing())
                {
                    await main.ConsolidateAsync();
                }
                else
                {
                    Win32.ShowWindow((IntPtr)main.Handle, VirtualBufferWin32.SW_MINIMIZE);
                }
                return;
            }

            var session = GetActiveSession();
            if (session == null || LifetimeService.Current.Passcode.IsLockscreenRequired)
            {
                await WindowContext.SwitchToMainAsync();
                return;
            }

            await RunSerializedNavAsync(async () =>
            {
                if (await SwitchToMainAsync(session) != null)
                {
                    await FollowBufferAsync(session, WindowContext.Main);
                }
            });
        }

        private async Task FollowBufferAsync(ISession session, WindowContext window)
        {
            if (WindowContext.Main != window || window?.GetNavigationService() is not { } navigation)
            {
                return;
            }

            long chatId = _state.SelectedChatId;
            long messageId = _state.GetCursorMessageId(chatId);
            long openChatId = navigation.GetChatFromBackStack()?.ChatId ?? 0;

            if (openChatId != chatId && session.ClientService.TryGetChat(chatId, out Chat chat))
            {
                // A window rebuilt from the tray has no UIA listeners at first, and a chat opened
                // before it does focuses the composer.
                for (int i = 0; i < 20 && !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged); i++)
                {
                    await Task.Delay(50);
                }

                // Pressing the key again closes the window without waiting for this.
                if (WindowContext.Main != window)
                {
                    return;
                }

                long loadId = GetMessageToLoad(session.Id, chatId, messageId);
                navigation.NavigateToChat(chat, loadId > 0 ? loadId : null, force: false, clearBackStack: true);

                for (int i = 0; i < 20 && GetWindowPosition(window) is var position && (position.ChatId != chatId || position.MessageId == 0); i++)
                {
                    await Task.Delay(50);
                }

                if (GetWindowPosition(window).MessageId == 0 && navigation.Frame?.Content is ChatPage { ViewModel.IsLoading: true })
                {
                    _lateOpen = new WindowPosition(session.Id, chatId, 0);
                }
            }

            // The window was brought up to open another chat, such as from a notification.
            if (GetWindowPosition(window).ChatId is var shownChatId and not 0 && shownChatId != chatId && shownChatId != openChatId)
            {
                SyncFromOpenWindow();
                return;
            }

            if (messageId == 0)
            {
                SyncFromOpenWindow();
                return;
            }

            _state.SyncFocusedMessage(session.Id, chatId, messageId);
            await FollowMessageAsync(session, chatId, messageId);
        }
    }
}
#endif
