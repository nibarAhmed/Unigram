//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using Telegram.Common;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.VirtualBuffer.Core;
using Telegram.Views;
using Telegram.Views.Settings;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;

namespace Telegram.VirtualBuffer
{
    public sealed partial class SettingsVirtualBufferPage : HostedPage
    {
        private static readonly int[] _idleMinutes = { 1, 2, 5, 10, 15, 30, 60 };

        private bool _loading;

        public SettingsVirtualBufferPage()
        {
            InitializeComponent();
            Transition = PageTransition.Entrance;
            Title = Strings.VirtualBuffer;

            AutomationProperties.SetName(SpeechModeComboBox, Strings.VirtualBufferSpeechModeLabel);
            SpeechModeComboBox.Items.Add(Strings.VirtualBufferSpeechModeAll);
            SpeechModeComboBox.Items.Add(Strings.VirtualBufferSpeechModeMentionsRepliesPrivate);
            SpeechModeComboBox.Items.Add(Strings.FilterMuted);

            foreach (var minutes in _idleMinutes)
            {
                IdleMinutesComboBox.Items.Add(Locale.Declension(Strings.R.Minutes, minutes));
            }

            SenderNameComboBox.Items.Add(Strings.VirtualBufferSenderNameNone);
            SenderNameComboBox.Items.Add(Strings.VirtualBufferSenderNameSent);
            SenderNameComboBox.Items.Add(Strings.VirtualBufferSenderNameReceived);
            SenderNameComboBox.Items.Add(Strings.VirtualBufferSenderNameAll);

            LoadValues();
        }

        private void LoadValues()
        {
            _loading = true;
            try
            {
                EnableCheckBox.IsChecked = AppSettings.VirtualBufferEnabled;
                ShowNotificationsCheckBox.IsChecked = AppSettings.VirtualBufferShowToasts;
                StayOnlineCheckBox.IsChecked = AppSettings.VirtualBufferStayOnline;
                IdleMinutesComboBox.SelectedIndex = Array.IndexOf(_idleMinutes, AppSettings.VirtualBufferIdleMinutes);
                SpeechModeComboBox.SelectedIndex = (int)AppSettings.VirtualBufferSpeechMode;
                UseUnigramChatFormatCheckBox.IsChecked = AppSettings.VirtualBufferUseUnigramChatFormat;
                var parts = AppSettings.VirtualBufferChatFormatParts;
                ChatPartTypeCheckBox.IsChecked = parts.HasFlag(ChatAnnouncementParts.Type);
                ChatPartUnreadCheckBox.IsChecked = parts.HasFlag(ChatAnnouncementParts.Unread);
                ChatPartMentionsCheckBox.IsChecked = parts.HasFlag(ChatAnnouncementParts.Mentions);
                ChatPartMutedCheckBox.IsChecked = parts.HasFlag(ChatAnnouncementParts.Muted);
                ChatPartPinnedCheckBox.IsChecked = parts.HasFlag(ChatAnnouncementParts.Pinned);
                ChatPartDraftCheckBox.IsChecked = parts.HasFlag(ChatAnnouncementParts.Draft);
                ChatPartLastMessageCheckBox.IsChecked = parts.HasFlag(ChatAnnouncementParts.LastMessage);
                ChatPartTimeCheckBox.IsChecked = parts.HasFlag(ChatAnnouncementParts.Time);

                var messageParts = AppSettings.VirtualBufferMessageFormatParts;
                SenderNameComboBox.SelectedIndex = (int)(messageParts & MessageAnnouncementParts.SenderName);
                MessagePartReactionsCheckBox.IsChecked = messageParts.HasFlag(MessageAnnouncementParts.Reactions);
                MessagePartLinksCheckBox.IsChecked = messageParts.HasFlag(MessageAnnouncementParts.LinkDescription);
                MessagePartRolesCheckBox.IsChecked = messageParts.HasFlag(MessageAnnouncementParts.Role);
                MessagePartNotSeenCheckBox.IsChecked = messageParts.HasFlag(MessageAnnouncementParts.NotSeen);
                MessagePartReplyQuoteCheckBox.IsChecked = messageParts.HasFlag(MessageAnnouncementParts.ReplyQuote);
                UpdateEnabledState();
            }
            finally
            {
                _loading = false;
            }
        }

        private void UpdateEnabledState()
        {
            bool enabled = AppSettings.VirtualBufferEnabled;
            bool customFormatEnabled = enabled && !AppSettings.VirtualBufferUseUnigramChatFormat;
            ShowNotificationsCheckBox.IsEnabled = enabled;
            StayOnlineCheckBox.IsEnabled = enabled;
            IdleMinutesComboBox.IsEnabled = enabled && AppSettings.VirtualBufferStayOnline;
            SpeechModeComboBox.IsEnabled = enabled;
            UseUnigramChatFormatCheckBox.IsEnabled = enabled;
            ChatPartTypeCheckBox.IsEnabled = customFormatEnabled;
            ChatPartUnreadCheckBox.IsEnabled = customFormatEnabled;
            ChatPartMentionsCheckBox.IsEnabled = customFormatEnabled;
            ChatPartMutedCheckBox.IsEnabled = customFormatEnabled;
            ChatPartPinnedCheckBox.IsEnabled = customFormatEnabled;
            ChatPartDraftCheckBox.IsEnabled = customFormatEnabled;
            ChatPartLastMessageCheckBox.IsEnabled = customFormatEnabled;
            ChatPartTimeCheckBox.IsEnabled = customFormatEnabled;
            SenderNameComboBox.IsEnabled = enabled;
            MessagePartReactionsCheckBox.IsEnabled = enabled;
            MessagePartLinksCheckBox.IsEnabled = enabled;
            MessagePartRolesCheckBox.IsEnabled = enabled;
            MessagePartNotSeenCheckBox.IsEnabled = enabled;
            MessagePartReplyQuoteCheckBox.IsEnabled = enabled;
            ShortcutsButton.IsEnabled = enabled;
        }

        private void EnableCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading)
            {
                return;
            }

            AppSettings.VirtualBufferEnabled = EnableCheckBox.IsChecked == true;
            UpdateEnabledState();
        }

        private void ShowNotificationsCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading)
            {
                return;
            }

            AppSettings.VirtualBufferShowToasts = ShowNotificationsCheckBox.IsChecked == true;
        }

        private void StayOnlineCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading)
            {
                return;
            }

            AppSettings.VirtualBufferStayOnline = StayOnlineCheckBox.IsChecked == true;
            UpdateEnabledState();
        }

        private void IdleMinutesComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || IdleMinutesComboBox.SelectedIndex < 0)
            {
                return;
            }

            AppSettings.VirtualBufferIdleMinutes = _idleMinutes[IdleMinutesComboBox.SelectedIndex];
        }

        private void SpeechModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || SpeechModeComboBox.SelectedIndex < 0)
            {
                return;
            }

            AppSettings.VirtualBufferSpeechMode = (VirtualBufferSpeechMode)SpeechModeComboBox.SelectedIndex;
        }

        private void UseUnigramChatFormatCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading)
            {
                return;
            }

            AppSettings.VirtualBufferUseUnigramChatFormat = UseUnigramChatFormatCheckBox.IsChecked == true;
            UpdateEnabledState();
        }

        private void ChatPartCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading)
            {
                return;
            }

            var parts = ChatAnnouncementParts.None;
            if (ChatPartTypeCheckBox.IsChecked == true) parts |= ChatAnnouncementParts.Type;
            if (ChatPartUnreadCheckBox.IsChecked == true) parts |= ChatAnnouncementParts.Unread;
            if (ChatPartMentionsCheckBox.IsChecked == true) parts |= ChatAnnouncementParts.Mentions;
            if (ChatPartMutedCheckBox.IsChecked == true) parts |= ChatAnnouncementParts.Muted;
            if (ChatPartPinnedCheckBox.IsChecked == true) parts |= ChatAnnouncementParts.Pinned;
            if (ChatPartDraftCheckBox.IsChecked == true) parts |= ChatAnnouncementParts.Draft;
            if (ChatPartLastMessageCheckBox.IsChecked == true) parts |= ChatAnnouncementParts.LastMessage;
            if (ChatPartTimeCheckBox.IsChecked == true) parts |= ChatAnnouncementParts.Time;

            AppSettings.VirtualBufferChatFormatParts = parts;
        }

        private void MessagePart_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading || SenderNameComboBox.SelectedIndex < 0)
            {
                return;
            }

            // The items are in the order of the SentName and ReceivedName bits.
            var parts = (MessageAnnouncementParts)SenderNameComboBox.SelectedIndex;
            if (MessagePartReactionsCheckBox.IsChecked == true) parts |= MessageAnnouncementParts.Reactions;
            if (MessagePartLinksCheckBox.IsChecked == true) parts |= MessageAnnouncementParts.LinkDescription;
            if (MessagePartRolesCheckBox.IsChecked == true) parts |= MessageAnnouncementParts.Role;
            if (MessagePartNotSeenCheckBox.IsChecked == true) parts |= MessageAnnouncementParts.NotSeen;
            if (MessagePartReplyQuoteCheckBox.IsChecked == true) parts |= MessageAnnouncementParts.ReplyQuote;

            AppSettings.VirtualBufferMessageFormatParts = parts;
        }

        private void ShortcutsButton_Click(object sender, RoutedEventArgs e)
        {
            var navigation = (WindowContext.Active ?? WindowContext.Main)?.GetNavigationService();
            navigation?.Navigate(typeof(SettingsShortcutsPage));
        }
    }
}
#endif
