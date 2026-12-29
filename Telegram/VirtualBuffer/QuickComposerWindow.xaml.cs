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
using Telegram.Services;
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
        private sealed class Draft
        {
            public VirtualBufferComposeViewModel ViewModel { get; init; }

            public DraftMessage Previous { get; init; }

            /// <summary>The text of <see cref="Previous"/> when it is being continued, otherwise null.</summary>
            public FormattedText InitialText { get; init; }

            public Action Closed { get; init; }

            public bool IsSending { get; set; }

            public bool IsSent { get; set; }
        }

        // Null while the window is parked.
        private Draft _draft;

        private AutocompleteCollection _autocomplete;

        internal QuickComposerWindow(WindowContext window, ISession session)
            : base(window)
        {
            InitializeComponent();

            Session = session;
            LanguageId = AppSettings.LanguagePackId;

            TextField.ClientService = session.ClientService;

            window.Closed += OnClosed;
            PreviewKeyDown += OnPreviewKeyDown;
        }

        internal ISession Session { get; }

        internal string LanguageId { get; }

        /// <summary>
        /// Goes through an open out of sight, so that everything one needs is back in memory. Only
        /// while the app has no window open: focus moves within the app, not away from another one.
        /// </summary>
        internal void Rehearse()
        {
            Window.Prepare();
            TextField.FocusInput(FocusState.Programmatic);
        }

        /// <param name="initialText">The text of <paramref name="previousDraft"/> when this window continues it, otherwise null.</param>
        internal void Open(VirtualBufferComposeViewModel viewModel, string title, string header, DraftMessage previousDraft, FormattedText initialText, Action closed)
        {
            _draft = new Draft
            {
                ViewModel = viewModel,
                Previous = previousDraft,
                InitialText = initialText,
                Closed = closed
            };

            Window.Title = title;
            TitleLabel.Text = Window.Title;
            HeaderLabel.Text = header;
            TextField.ChatId = viewModel.Chat.Id;

            if (initialText != null)
            {
                TextField.SetText(initialText);
            }

            TextField.FocusInput(FocusState.Programmatic);
        }

        protected override UIElement TitleBarElement => TitleBarHandle;

        protected override void OnWindowCloseRequested(WindowCloseRequestedEventArgs args)
        {
            args.Handled = true;
            Dismiss();
        }

        private void OnClosed(object sender, EventArgs e)
        {
            Release();
        }

        private void Dismiss()
        {
            Release();
            Window.Park();
        }

        private void Release()
        {
            if (_draft is not { } draft)
            {
                return;
            }

            _draft = null;

            if (!draft.IsSending)
            {
                UpdateDraft(draft, TextField.GetFormattedText(clear: false, parseMarkdown: false));
            }

            SetAutocomplete(null);
            TextField.ClearText();

            // Before the window is hidden: only the foreground window can hand the foreground over.
            draft.Closed();
        }

        private void OnTextFieldLoaded(object sender, RoutedEventArgs e)
        {
            // Focusing a parked window would take the focus from the app's other windows.
            if (_draft != null)
            {
                TextField.FocusInput(FocusState.Programmatic);
            }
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
                    Dismiss();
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

                var viewModel = _draft.ViewModel;
                var chat = viewModel.Chat;
                bool guestBots = chat.Type is not ChatTypeSecret;
                bool members = chat.Type is ChatTypeBasicGroup or ChatTypeSupergroup { IsChannel: false };

                var collection = new UsernameCollection(viewModel.ClientService, chat.Id, viewModel.TopicId, result, index == 0, guestBots, members, false);
                SetAutocomplete(collection, recycle: prev is UsernameCollection);
            }
            else if (entity == AutocompleteEntity.Hashtag)
            {
                if (prev is SearchHashtagsCollection && prev.Query.Equals(result))
                {
                    return;
                }

                var collection = new SearchHashtagsCollection(Session.ClientService, result);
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
            Dismiss();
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
            if (_draft is not { IsSending: false } draft)
            {
                return;
            }

            var text = TextField.GetFormattedText(clear: false, parseMarkdown: true);
            if (string.IsNullOrWhiteSpace(text?.Text))
            {
                Dismiss();
                return;
            }

            draft.IsSending = true;

            var response = await draft.ViewModel.SendTextAsync(text);

            draft.IsSending = false;
            draft.IsSent = response is Message;

            // Closed in the meantime, and maybe open again for another message.
            if (_draft != draft)
            {
                UpdateDraft(draft, text);
            }
            else if (draft.IsSent)
            {
                Dismiss();
            }
            else
            {
                Window.Activate();
                TextField.FocusInput(FocusState.Programmatic);
            }
        }

        private static void UpdateDraft(Draft draft, FormattedText text)
        {
            if (draft.IsSent)
            {
                // Sending clears the chat's draft, including one that this window never showed.
                if (draft.InitialText == null && draft.Previous != null)
                {
                    SetDraft(draft, draft.Previous);
                }
            }
            else if (string.IsNullOrWhiteSpace(text?.Text))
            {
                if (draft.InitialText != null)
                {
                    SetDraft(draft, null);
                }
            }
            else if (draft.Previous?.Content is not DraftMessageContentRichMessage && !AreFormattedTextsEqual(text, draft.InitialText))
            {
                SetDraft(draft, new DraftMessage(draft.ViewModel.ReplyTo, 0, new DraftMessageContentText(text, null), 0, null));
            }
        }

        private static void SetDraft(Draft draft, DraftMessage message)
        {
            var viewModel = draft.ViewModel;
            viewModel.ClientService.Send(new SetChatDraftMessage(viewModel.Chat.Id, viewModel.OutgoingTopicId, message));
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
