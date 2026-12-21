//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Telegram.Common;
using Telegram.Controls.Chats;
using Telegram.Controls.RichEditor;
using Telegram.Host;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Text.Core;

namespace Telegram.VirtualBuffer
{
    internal sealed class QuickComposerWindow
    {
        private readonly Window _window;
        private readonly Grid _root;
        private readonly MessageTextBox _editor;
        private readonly ListView _autocompleteList;
        private readonly Button _cancelButton;
        private readonly Button _sendButton;
        private readonly IClientService _clientService;
        private readonly INotificationsService _notificationsService;
        private readonly long _chatId;
        private readonly long _replyToMessageId;
        private readonly FormattedText _initialDraft;
        private readonly bool _loadedFromDraft;
        private readonly Action _onClosed;
        private readonly Action<string> _announceFailure;
        private AutocompleteCollection _autocomplete;
        private bool _closing;
        private bool _sending;
        private bool _sent;
        private bool _draftHandled;

        public QuickComposerWindow(
            IClientService clientService,
            INotificationsService notificationsService,
            ISettingsService settings,
            long chatId,
            string chatTitle,
            long replyToMessageId,
            string replySenderName,
            string replyPreview,
            FormattedText initialDraft,
            ElementTheme theme,
            Action onClosed,
            Action<string> announceFailure)
        {
            _clientService = clientService;
            _notificationsService = notificationsService;
            _chatId = chatId;
            _replyToMessageId = replyToMessageId;
            _loadedFromDraft = initialDraft != null && !string.IsNullOrWhiteSpace(initialDraft.Text);
            _initialDraft = _loadedFromDraft ? initialDraft : null;
            _onClosed = onClosed;
            _announceFailure = announceFailure;

            bool isPrivateChat = clientService.TryGetChat(chatId, out var chat)
                && chat.Type is ChatTypePrivate or ChatTypeSecret;

            string title;
            if (replyToMessageId != 0)
            {
                if (!string.IsNullOrEmpty(replySenderName))
                {
                    title = isPrivateChat || string.Equals(replySenderName, chatTitle, StringComparison.OrdinalIgnoreCase)
                        ? $"Reply to {replySenderName}"
                        : $"Reply to {replySenderName} - {chatTitle}";
                }
                else
                {
                    title = $"{VirtualBufferStrings.QuickReplyTitle} - {chatTitle}";
                }
            }
            else
            {
                title = $"{VirtualBufferStrings.QuickComposeTitle} - {chatTitle}";
            }

            _window = new Window
            {
                Title = title
            };

            _root = new Grid
            {
                Padding = new Thickness(16),
                RowSpacing = 8,
                RequestedTheme = theme
            };
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _root.PreviewKeyDown += OnRootPreviewKeyDown;

            var header = new TextBlock
            {
                Text = replyToMessageId != 0 && !string.IsNullOrEmpty(replyPreview)
                    ? $"{chatTitle} — {replyPreview}"
                    : chatTitle,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetRow(header, 0);
            _root.Children.Add(header);

            _autocompleteList = new ListView
            {
                Visibility = Visibility.Collapsed,
                MaxHeight = 140,
                IsItemClickEnabled = true,
                SelectionMode = ListViewSelectionMode.Single,
                AllowFocusOnInteraction = false,
                IsTabStop = false
            };
            _autocompleteList.ContainerContentChanging += OnAutocompleteContainerContentChanging;
            _autocompleteList.ItemClick += OnAutocompleteItemClick;
            Grid.SetRow(_autocompleteList, 1);
            _root.Children.Add(_autocompleteList);

            _editor = new MessageTextBox
            {
                ClientService = clientService,
                ChatId = chatId,
                PlaceholderText = Strings.Message,
                TextInputScope = CoreTextInputScope.Chat,
                IsSubmitEnabled = true,
                AcceptsReturn = true,
                ControlledList = _autocompleteList,
                MinHeight = 64,
                MaxHeight = 200,
                VerticalAlignment = VerticalAlignment.Stretch
            };

            _editor.Submitted += OnEditorSubmitted;
            _editor.SelectionChanged += OnEditorSelectionChanged;
            _editor.PreviewKeyDown += OnEditorPreviewKeyDown;
            if (_loadedFromDraft)
            {
                _editor.SetText(initialDraft);
            }
            Grid.SetRow(_editor, 2);
            _root.Children.Add(_editor);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 8
            };

            _sendButton = new Button
            {
                Content = Strings.Send
            };
            if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentObj) && accentObj is Style accentStyle)
            {
                _sendButton.Style = accentStyle;
            }
            AutomationProperties.SetName(_sendButton, Strings.Send);
            _sendButton.Click += OnSendClick;
            buttons.Children.Add(_sendButton);

            _cancelButton = new Button
            {
                Content = Strings.Cancel
            };
            AutomationProperties.SetName(_cancelButton, Strings.Cancel);
            _cancelButton.Click += OnCancelClick;
            buttons.Children.Add(_cancelButton);

            Grid.SetRow(buttons, 3);
            _root.Children.Add(buttons);

            _window.Content = _root;
            _window.Closed += OnClosed;
            _window.AppWindow?.Resize(new SizeInt32(540, 260));
        }

        public void Show()
        {
            _window.Activate();
            Win32.SetForegroundWindow(WindowContext.GetWindowHandle(_window));
            _editor.Loaded += OnEditorLoaded;
            _editor.FocusInput(FocusState.Programmatic);
        }

        public void FocusExisting()
        {
            if (_closing)
            {
                return;
            }

            _window.Activate();
            Win32.SetForegroundWindow(WindowContext.GetWindowHandle(_window));
            _editor.FocusInput(FocusState.Programmatic);
        }

        private void OnEditorLoaded(object sender, RoutedEventArgs e)
        {
            _editor.Loaded -= OnEditorLoaded;
            _editor.FocusInput(FocusState.Programmatic);
        }

        private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape)
            {
                if (_autocomplete != null && _autocompleteList.Visibility == Visibility.Visible)
                {
                    SetAutocomplete(null);
                    e.Handled = true;
                    return;
                }

                e.Handled = true;
                CloseAndRestore();
            }
        }

        private void OnEditorPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == (VirtualKey)229 || _editor.HasOpenSuggestions)
            {
                return;
            }

            if (_autocomplete == null || _autocompleteList.Visibility != Visibility.Visible || _autocompleteList.Items.Count == 0)
            {
                return;
            }

            var modifiers = WindowContext.KeyModifiers();

            switch (e.Key)
            {
                case VirtualKey.Up or VirtualKey.Down when modifiers == VirtualKeyModifiers.None:
                    {
                        _autocompleteList.SelectionMode = ListViewSelectionMode.Single;
                        int next = _autocompleteList.SelectedIndex + (e.Key == VirtualKey.Up ? -1 : 1);
                        if (next >= 0 && next < _autocompleteList.Items.Count)
                        {
                            _autocompleteList.SelectedIndex = next;
                            _autocompleteList.ScrollIntoView(_autocompleteList.SelectedItem);
                        }

                        e.Handled = true;
                        break;
                    }

                case VirtualKey.Tab or VirtualKey.Enter when modifiers != VirtualKeyModifiers.Shift
                    && (_autocomplete.InsertOnKeyDown || _autocompleteList.SelectedItem != null):
                    {
                        int idx = Math.Max(0, _autocompleteList.SelectedIndex);
                        if (idx < _autocompleteList.Items.Count)
                        {
                            AcceptAutocompleteItem(_autocompleteList.Items[idx]);
                            e.Handled = true;
                        }

                        break;
                    }
            }
        }

        private async void OnEditorSubmitted(object sender, EventArgs e)
        {
            await SendAsync();
        }

        private void OnEditorSelectionChanged(object sender, EventArgs e)
        {
            UpdateAutocomplete();
        }

        private void UpdateAutocomplete()
        {
            if (_closing || _editor.IsEmpty || !_editor.IsSelectionEmpty)
            {
                SetAutocomplete(null);
                return;
            }

            if (!_editor.TryGetQuery(out AutocompleteEntity entity, out string result, out int index))
            {
                SetAutocomplete(null);
                return;
            }

            var prev = _autocomplete?.Source;

            if (entity == AutocompleteEntity.Username)
            {
                if (prev is UsernameCollection && prev.Query.Equals(result))
                {
                    return;
                }

                _clientService.TryGetChat(_chatId, out Chat chat);
                bool guestBots = chat?.Type is not ChatTypeSecret;
                bool members = chat?.Type is ChatTypeBasicGroup or ChatTypeSupergroup { IsChannel: false };

                var collection = new UsernameCollection(_clientService, _chatId, null, result, index == 0, guestBots, members, false);
                SetAutocomplete(collection, recycle: prev is UsernameCollection);
            }
            else if (entity == AutocompleteEntity.Hashtag)
            {
                if (prev is SearchHashtagsCollection && prev.Query.Equals(result))
                {
                    return;
                }

                var collection = new SearchHashtagsCollection(_clientService, result);
                SetAutocomplete(collection, recycle: prev is SearchHashtagsCollection);
            }
            else
            {
                SetAutocomplete(null);
            }
        }

        private void SetAutocomplete(IAutocompleteCollection collection, bool recycle = false)
        {
            if (collection == null)
            {
                _autocomplete = null;
                _autocompleteList.Visibility = Visibility.Collapsed;
                _autocompleteList.ItemsSource = null;
                return;
            }

            if (_autocomplete == null)
            {
                _autocomplete = new AutocompleteCollection(collection);
                _autocompleteList.ItemsSource = _autocomplete;
                _autocompleteList.Visibility = Visibility.Visible;
            }
            else if (_autocomplete.Source != collection)
            {
                if (recycle)
                {
                    _autocomplete.Update(collection);
                }
                else
                {
                    _autocomplete = new AutocompleteCollection(collection);
                    _autocompleteList.ItemsSource = _autocomplete;
                }

                _autocompleteList.Visibility = Visibility.Visible;
            }
        }

        private void OnAutocompleteContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue)
            {
                return;
            }

            string label = FormatAutocompleteItem(args.Item);
            if (args.ItemContainer.ContentTemplateRoot is TextBlock tb)
            {
                tb.Text = label;
            }
            else
            {
                args.ItemContainer.Content = new TextBlock
                {
                    Text = label,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
            }

            AutomationProperties.SetName(args.ItemContainer, label);
            args.Handled = true;
        }

        private static string FormatAutocompleteItem(object item)
        {
            if (item is User user)
            {
                string fullName = user.FullName();
                if (user.HasActiveUsername(out string username))
                {
                    return string.IsNullOrEmpty(fullName)
                        ? "@" + username
                        : $"{fullName} (@{username})";
                }

                return fullName;
            }

            return item?.ToString() ?? string.Empty;
        }

        private void OnAutocompleteItemClick(object sender, ItemClickEventArgs e)
        {
            AcceptAutocompleteItem(e.ClickedItem);
        }

        private void AcceptAutocompleteItem(object item)
        {
            if (item == null || !_editor.TryGetQuery(out AutocompleteEntity entity, out string result, out int index))
            {
                return;
            }

            if (item is User user && entity == AutocompleteEntity.Username)
            {
                string username = user.ActiveUsername(result);
                if (string.IsNullOrEmpty(username))
                {
                    string name = string.IsNullOrEmpty(user.FirstName) ? user.LastName : user.FirstName;
                    if (MessageTextBox.IsUnsafe(name))
                    {
                        name = Strings.Username;
                    }

                    _editor.ReplaceQuery(index, new FormattedText(name + " ", new[] { new TextEntity(0, name.Length, new TextEntityTypeMentionName(user.Id)) }));
                }
                else
                {
                    _editor.ReplaceQuery(index, new FormattedText($"@{username} ", Array.Empty<TextEntity>()));
                }

                SetAutocomplete(null);
            }
            else if (item is string hashtag && entity == AutocompleteEntity.Hashtag)
            {
                _editor.ReplaceQuery(index, new FormattedText($"{hashtag} ", Array.Empty<TextEntity>()));
                SetAutocomplete(null);
            }
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            CloseAndRestore();
        }

        private async void OnSendClick(object sender, RoutedEventArgs e)
        {
            await SendAsync();
        }

        private async Task SendAsync()
        {
            if (_closing || _sending)
            {
                return;
            }

            var formatted = _editor.GetFormattedText(clear: false, parseMarkdown: true);
            if (formatted == null || string.IsNullOrWhiteSpace(formatted.Text))
            {
                CloseAndRestore();
                return;
            }

            _sending = true;
            _editor.IsEnabled = false;
            _sendButton.IsEnabled = false;

            InputMessageReplyTo replyTo = _replyToMessageId != 0
                ? new InputMessageReplyToMessage(_replyToMessageId, null, 0, null)
                : null;

            var content = new InputMessageText(formatted, null, false);
            var response = await _clientService.SendAsync(new SendMessage(_chatId, null, replyTo, null, content));
            _sending = false;

            if (response is Message)
            {
                _sent = true;
                if (_loadedFromDraft)
                {
                    _clientService.Send(new SetChatDraftMessage(_chatId, null, null));
                }

                _notificationsService?.PlaySound(true);
                CloseAndRestore();
            }
            else
            {
                if (!_closing)
                {
                    _editor.IsEnabled = true;
                    _sendButton.IsEnabled = true;
                    _editor.FocusInput(FocusState.Programmatic);
                }

                _announceFailure?.Invoke(VirtualBufferStrings.MessageNotSent);
            }
        }

        private void SaveDraftIfNeeded()
        {
            if (_draftHandled || _sent)
            {
                return;
            }

            _draftHandled = true;

            try
            {
                var formatted = _editor.GetFormattedText(clear: false, parseMarkdown: false);
                if (_loadedFromDraft && AreFormattedTextsEqual(formatted, _initialDraft))
                {
                    return;
                }

                if (formatted != null && !string.IsNullOrWhiteSpace(formatted.Text))
                {
                    InputMessageReplyTo inputReply = _replyToMessageId != 0
                        ? new InputMessageReplyToMessage(_replyToMessageId, null, 0, null)
                        : null;

                    var draft = new DraftMessage(inputReply, 0, new DraftMessageContentText(formatted, null), 0, null);
                    _clientService.Send(new SetChatDraftMessage(_chatId, null, draft));
                }
                else if (_loadedFromDraft)
                {
                    _clientService.Send(new SetChatDraftMessage(_chatId, null, null));
                }
            }
            catch
            {
            }
        }

        private static bool AreFormattedTextsEqual(FormattedText a, FormattedText b)
        {
            string textA = (a?.Text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            string textB = (b?.Text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            if (!string.Equals(textA, textB, StringComparison.Ordinal))
            {
                return false;
            }

            int countA = a?.Entities?.Count ?? 0;
            int countB = b?.Entities?.Count ?? 0;
            if (countA != countB)
            {
                return false;
            }

            for (int i = 0; i < countA; i++)
            {
                var ea = a.Entities[i];
                var eb = b.Entities[i];
                if (ea.Offset != eb.Offset || ea.Length != eb.Length || ea.Type?.GetType() != eb.Type?.GetType())
                {
                    return false;
                }
            }

            return true;
        }

        private void CloseAndRestore()
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            SaveDraftIfNeeded();
            _window.Close();
        }

        private void OnClosed(object sender, WindowEventArgs args)
        {
            _closing = true;
            SaveDraftIfNeeded();
            _window.Closed -= OnClosed;
            _root.PreviewKeyDown -= OnRootPreviewKeyDown;
            _editor.Submitted -= OnEditorSubmitted;
            _editor.SelectionChanged -= OnEditorSelectionChanged;
            _editor.PreviewKeyDown -= OnEditorPreviewKeyDown;
            _autocompleteList.ContainerContentChanging -= OnAutocompleteContainerContentChanging;
            _autocompleteList.ItemClick -= OnAutocompleteItemClick;
            _cancelButton.Click -= OnCancelClick;
            _sendButton.Click -= OnSendClick;
            _onClosed?.Invoke();
        }
    }
}
#endif
