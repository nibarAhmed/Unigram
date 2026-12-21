//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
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
        private bool _loading;

        public SettingsVirtualBufferPage()
        {
            InitializeComponent();
            Transition = PageTransition.Entrance;
            Title = VirtualBufferStrings.Title;

            MainSection.Header = VirtualBufferStrings.SettingsHeader;
            MainSection.Footer = VirtualBufferStrings.SettingsFooter;

            EnableCheckBox.Content = VirtualBufferStrings.EnableToggle;
            ShowNotificationsCheckBox.Content = VirtualBufferStrings.ShowNotificationsToggle;
            SpeakActionsCheckBox.Content = VirtualBufferStrings.SpeakChatActionsToggle;

            SpeechModeSection.Header = VirtualBufferStrings.SpeechModeLabel;
            AutomationProperties.SetName(SpeechModeComboBox, VirtualBufferStrings.SpeechModeLabel);
            SpeechModeComboBox.Items.Add(VirtualBufferStrings.SpeechModeAll);
            SpeechModeComboBox.Items.Add(VirtualBufferStrings.SpeechModeMentionsRepliesPrivate);
            SpeechModeComboBox.Items.Add(VirtualBufferStrings.SpeechModeMuted);

            ChatFormatSection.Header = VirtualBufferStrings.ChatFormatHeader;
            ChatFormatSection.Footer = VirtualBufferStrings.ChatFormatFooter;
            UseUnigramChatFormatCheckBox.Content = VirtualBufferStrings.UseUnigramChatFormatToggle;
            ChatPartTypeCheckBox.Content = VirtualBufferStrings.ChatPartType;
            ChatPartUnreadCheckBox.Content = VirtualBufferStrings.ChatPartUnread;
            ChatPartMentionsCheckBox.Content = VirtualBufferStrings.ChatPartMentions;
            ChatPartMutedCheckBox.Content = VirtualBufferStrings.ChatPartMuted;
            ChatPartPinnedCheckBox.Content = VirtualBufferStrings.ChatPartPinned;
            ChatPartDraftCheckBox.Content = VirtualBufferStrings.ChatPartDraft;
            ChatPartLastMessageCheckBox.Content = VirtualBufferStrings.ChatPartLastMessage;
            ChatPartTimeCheckBox.Content = VirtualBufferStrings.ChatPartTime;

            ShortcutsButton.Content = VirtualBufferStrings.ConfigureShortcuts;

            LoadValues();
        }

        private void LoadValues()
        {
            _loading = true;
            try
            {
                EnableCheckBox.IsChecked = AppSettings.VirtualBufferEnabled;
                ShowNotificationsCheckBox.IsChecked = AppSettings.VirtualBufferShowToasts;
                SpeakActionsCheckBox.IsChecked = AppSettings.VirtualBufferSpeakChatActions;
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
            SpeakActionsCheckBox.IsEnabled = enabled;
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

        private void SpeakActionsCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading)
            {
                return;
            }

            AppSettings.VirtualBufferSpeakChatActions = SpeakActionsCheckBox.IsChecked == true;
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

        private void ShortcutsButton_Click(object sender, RoutedEventArgs e)
        {
            var navigation = (WindowContext.Active ?? WindowContext.Main)?.GetNavigationService();
            navigation?.Navigate(typeof(SettingsShortcutsPage));
        }
    }
}
#endif
