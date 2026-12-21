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
            ShowNotificationsCheckBox.IsEnabled = enabled;
            SpeakActionsCheckBox.IsEnabled = enabled;
            SpeechModeComboBox.IsEnabled = enabled;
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

        private void ShortcutsButton_Click(object sender, RoutedEventArgs e)
        {
            var navigation = (WindowContext.Active ?? WindowContext.Main)?.GetNavigationService();
            navigation?.Navigate(typeof(SettingsShortcutsPage));
        }
    }
}
#endif
