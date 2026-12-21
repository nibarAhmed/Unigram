//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Navigation;
using Telegram.ViewModels.Settings;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsAdvancedPage : HostedPage
    {
        public SettingsAdvancedViewModel ViewModel => DataContext as SettingsAdvancedViewModel;

        public SettingsAdvancedPage()
        {
            InitializeComponent();
            Transition = PageTransition.Entrance;
            Title = Strings.PrivacyAdvanced;

            // The Store serves a single channel: the app channel's beta builds are only reachable
            // by a sideloaded package.
            if (ApiInfo.IsPackagedRelease)
            {
                FindName(nameof(BetaUpdates));
            }

#if WINUI3
            FindName(nameof(VirtualBuffer));
#endif
        }

        private void Shortcuts_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.NavigationService.Navigate(typeof(SettingsShortcutsPage));
        }

        private void VirtualBuffer_Click(object sender, RoutedEventArgs e)
        {
#if WINUI3
            ViewModel.NavigationService.Navigate(typeof(Telegram.VirtualBuffer.SettingsVirtualBufferPage));
#endif
        }
    }
}
