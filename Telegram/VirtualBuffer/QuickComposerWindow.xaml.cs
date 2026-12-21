//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Chats;
using Telegram.Controls.RichEditor;
using Telegram.Navigation;
using Telegram.Td.Api;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Telegram.VirtualBuffer
{
    public sealed partial class QuickComposerWindow : WindowContent
    {
        private readonly VirtualBufferComposeViewModel _viewModel;
        private readonly DraftMessage _previousDraft;
        private readonly FormattedText _initialText;
        private readonly Action _closed;

        private AutocompleteCollection _autocomplete;
        private bool _sending;
        private bool _sent;

        /// <param name="initialText">The text of <paramref name="previousDraft"/> when this window continues it, otherwise null.</param>
        internal QuickComposerWindow(WindowContext window, VirtualBufferComposeViewModel viewModel, string header, DraftMessage previousDraft, FormattedText initialText, Action closed)
            : base(window)
        {
            InitializeComponent();

            _viewModel = viewModel;
            _previousDraft = previousDraft;
            _initialText = initialText;
            _closed = closed;

            TitleLabel.Text = window.Title;
            HeaderLabel.Text = header;

            TextField.ClientService = viewModel.ClientService;
            TextField.ChatId = viewModel.Chat.Id;

            if (initialText != null)
            {
                TextField.SetText(initialText);
            }

            PreviewKeyDown += OnPreviewKeyDown;
        }

        protected override UIElement TitleBarElement => TitleBarHandle;

        protected override void OnWindowClosed()
        {
            if (!_sending)
            {
                UpdateDraft(TextField.GetFormattedText(clear: false, parseMarkdown: false));
            }

            _closed();
        }

        private void OnTextFieldLoaded(object sender, RoutedEventArgs e)
        {
            TextField.FocusInput(FocusState.Programmatic);
        }

        private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;

                if (_autocomplete != null)
                {
                    SetAutocomplete(null);
                }
                else
                {
                    Window.Close();
                }
            }
        }

        private void OnTextFieldPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == (VirtualKey)229 || TextField.HasOpenSuggestions)
            {
                return;
            }

            if (_autocomplete == null || ListAutocomplete.Visibility != Visibility.Visible || ListAutocomplete.Items.Count == 0)
            {
                return;
            }

            var modifiers = WindowContext.KeyModifiers();

            switch (e.Key)
            {
                case VirtualKey.Up or VirtualKey.Down when modifiers == VirtualKeyModifiers.None:
                    {
                        ListAutocomplete.SelectionMode = ListViewSelectionMode.Single;
                        int next = ListAutocomplete.SelectedIndex + (e.Key == VirtualKey.Up ? -1 : 1);
                        if (next >= 0 && next < ListAutocomplete.Items.Count)
                        {
                            ListAutocomplete.SelectedIndex = next;
                            ListAutocomplete.ScrollIntoView(ListAutocomplete.SelectedItem);
                        }

                        e.Handled = true;
                        break;
                    }

                case VirtualKey.Tab or VirtualKey.Enter when modifiers != VirtualKeyModifiers.Shift
                    && (_autocomplete.InsertOnKeyDown || ListAutocomplete.SelectedItem != null):
                    {
                        int idx = Math.Max(0, ListAutocomplete.SelectedIndex);
                        if (idx < ListAutocomplete.Items.Count)
                        {
                            AcceptAutocompleteItem(ListAutocomplete.Items[idx]);
                            e.Handled = true;
                        }

                        break;
                    }
            }
        }

        private void UpdateAutocomplete()
        {
            if (TextField.IsEmpty || !TextField.IsSelectionEmpty)
            {
                SetAutocomplete(null);
                return;
            }

            if (!TextField.TryGetQuery(out AutocompleteEntity entity, out string result, out int index))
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

                var chat = _viewModel.Chat;
                bool guestBots = chat.Type is not ChatTypeSecret;
                bool members = chat.Type is ChatTypeBasicGroup or ChatTypeSupergroup { IsChannel: false };

                var collection = new UsernameCollection(_viewModel.ClientService, chat.Id, _viewModel.TopicId, result, index == 0, guestBots, members, false);
                SetAutocomplete(collection, recycle: prev is UsernameCollection);
            }
            else if (entity == AutocompleteEntity.Hashtag)
            {
                if (prev is SearchHashtagsCollection && prev.Query.Equals(result))
                {
                    return;
                }

                var collection = new SearchHashtagsCollection(_viewModel.ClientService, result);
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
                ListAutocomplete.Visibility = Visibility.Collapsed;
                ListAutocomplete.ItemsSource = null;
                return;
            }

            if (_autocomplete == null)
            {
                _autocomplete = new AutocompleteCollection(collection);
                ListAutocomplete.ItemsSource = _autocomplete;
                ListAutocomplete.Visibility = Visibility.Visible;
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
                    ListAutocomplete.ItemsSource = _autocomplete;
                }

                ListAutocomplete.Visibility = Visibility.Visible;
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
            if (item == null || !TextField.TryGetQuery(out AutocompleteEntity entity, out string result, out int index))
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

                    TextField.ReplaceQuery(index, new FormattedText(name + " ", new[] { new TextEntity(0, name.Length, new TextEntityTypeMentionName(user.Id)) }));
                }
                else
                {
                    TextField.ReplaceQuery(index, new FormattedText($"@{username} ", Array.Empty<TextEntity>()));
                }

                SetAutocomplete(null);
            }
            else if (item is string hashtag && entity == AutocompleteEntity.Hashtag)
            {
                TextField.ReplaceQuery(index, new FormattedText($"{hashtag} ", Array.Empty<TextEntity>()));
                SetAutocomplete(null);
            }
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            Window.Close();
        }

        private async void OnSendClick(object sender, RoutedEventArgs e)
        {
            await SendAsync();
        }

        private async void OnSubmitted(object sender, EventArgs e)
        {
            await SendAsync();
        }

        private void OnTextFieldSelectionChanged(object sender, EventArgs e)
        {
            UpdateAutocomplete();
        }

        private async Task SendAsync()
        {
            if (_sending)
            {
                return;
            }

            var window = Window;
            var text = TextField.GetFormattedText(clear: false, parseMarkdown: true);
            if (string.IsNullOrWhiteSpace(text?.Text))
            {
                window.Close();
                return;
            }

            _sending = true;

            var response = await _viewModel.SendTextAsync(text);

            _sending = false;
            _sent = response is Message;

            if (IsConnected && _sent)
            {
                window.Close();
            }
            else if (IsConnected)
            {
                window.Activate();
                TextField.FocusInput(FocusState.Programmatic);
            }
            else
            {
                UpdateDraft(text);
            }
        }

        private void UpdateDraft(FormattedText text)
        {
            if (_sent)
            {
                // Sending clears the chat's draft, including one that this window never showed.
                if (_initialText == null && _previousDraft != null)
                {
                    SetDraft(_previousDraft);
                }
            }
            else if (string.IsNullOrWhiteSpace(text?.Text))
            {
                if (_initialText != null)
                {
                    SetDraft(null);
                }
            }
            else if (_previousDraft?.Content is not DraftMessageContentRichMessage && !AreFormattedTextsEqual(text, _initialText))
            {
                SetDraft(new DraftMessage(_viewModel.ReplyTo, 0, new DraftMessageContentText(text, null), 0, null));
            }
        }

        private void SetDraft(DraftMessage draft)
        {
            _viewModel.ClientService.Send(new SetChatDraftMessage(_viewModel.Chat.Id, _viewModel.OutgoingTopicId, draft));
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
    }
}
#endif
