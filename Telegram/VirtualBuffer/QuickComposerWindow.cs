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
using Telegram.Controls.RichEditor;
using Telegram.Host;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.Graphics;
using Windows.System;

namespace Telegram.VirtualBuffer
{
    internal sealed class QuickComposerWindow
    {
        private readonly Window _window;
        private readonly MessageTextBox _editor;
        private readonly IClientService _clientService;
        private readonly ISettingsService _settings;
        private readonly long _chatId;
        private readonly long _replyToMessageId;
        private readonly Action _onClosed;
        private readonly Action<string> _announceFailure;
        private bool _closing;
        private bool _sending;

        public QuickComposerWindow(
            IClientService clientService,
            ISettingsService settings,
            long chatId,
            string chatTitle,
            long replyToMessageId,
            string replyPreview,
            ElementTheme theme,
            Action onClosed,
            Action<string> announceFailure)
        {
            _clientService = clientService;
            _settings = settings;
            _chatId = chatId;
            _replyToMessageId = replyToMessageId;
            _onClosed = onClosed;
            _announceFailure = announceFailure;

            _window = new Window
            {
                Title = replyToMessageId != 0
                    ? $"{VirtualBufferStrings.QuickReplyTitle} - {chatTitle}"
                    : $"{VirtualBufferStrings.QuickComposeTitle} - {chatTitle}"
            };

            var root = new Grid
            {
                Padding = new Thickness(16),
                RowSpacing = 8,
                RequestedTheme = theme
            };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new TextBlock
            {
                Text = replyToMessageId != 0 && !string.IsNullOrEmpty(replyPreview)
                    ? $"{chatTitle} — {replyPreview}"
                    : chatTitle,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            _editor = new MessageTextBox
            {
                ClientService = clientService,
                ChatId = chatId,
                PlaceholderText = Strings.Message,
                MinHeight = 64,
                MaxHeight = 200,
                VerticalAlignment = VerticalAlignment.Stretch
            };

            if (Application.Current.Resources.TryGetValue("MessageTextBoxComposerStyle", out var styleObj) && styleObj is Style composerStyle)
            {
                _editor.Style = composerStyle;
            }

            AutomationProperties.SetName(_editor, _window.Title);
            _editor.PreviewKeyDown += OnEditorPreviewKeyDown;
            Grid.SetRow(_editor, 1);
            root.Children.Add(_editor);

            _window.Content = root;
            _window.Closed += OnClosed;
            _window.AppWindow?.Resize(new SizeInt32(520, 180));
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

        private async void OnEditorPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                CloseAndRestore();
                return;
            }

            if (e.Key == VirtualKey.Enter)
            {
                var ctrlDown = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                var shiftDown = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

                bool sendByCtrlEnter = !AppSettings.IsSendByEnterEnabled;
                bool shouldSend = sendByCtrlEnter
                    ? (ctrlDown && !shiftDown)
                    : (!ctrlDown && !shiftDown);

                if (shouldSend)
                {
                    e.Handled = true;
                    await SendAsync();
                }
            }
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

            InputMessageReplyTo replyTo = _replyToMessageId != 0
                ? new InputMessageReplyToMessage(_replyToMessageId, null, 0, null)
                : null;

            var content = new InputMessageText(formatted, null, false);
            var response = await _clientService.SendAsync(new SendMessage(_chatId, null, replyTo, null, content));
            _sending = false;

            if (response is Message)
            {
                SoundEffects.Play(SoundEffect.Sent);
                CloseAndRestore();
            }
            else
            {
                if (!_closing)
                {
                    _editor.IsEnabled = true;
                    _editor.FocusInput(FocusState.Programmatic);
                }

                _announceFailure?.Invoke(VirtualBufferStrings.MessageNotSent);
            }
        }

        private void CloseAndRestore()
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            _window.Close();
        }

        private void OnClosed(object sender, WindowEventArgs args)
        {
            _closing = true;
            _window.Closed -= OnClosed;
            _editor.PreviewKeyDown -= OnEditorPreviewKeyDown;
            _onClosed?.Invoke();
        }
    }
}
#endif
