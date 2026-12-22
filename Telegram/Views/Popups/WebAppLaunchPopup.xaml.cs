//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td;
using Telegram.Td.Api;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Popups
{
    public sealed partial class WebAppLaunchPopup : ModalPopup
    {
        private readonly INavigationService _navigationService;
        private readonly long _botUserId;

        public WebAppLaunchPopup(IClientService clientService, INavigationService navigationService, User botUser, bool requestWriteAccess)
        {
            InitializeComponent();

            _navigationService = navigationService;
            _botUserId = botUser.Id;

            Photo.Source = ProfilePictureSource.User(clientService, botUser);
            Identity.SetStatus(clientService, botUser, BotVerified);

            Title.Text = botUser.FullName();

            var markdown = ClientEx.ParseMarkdown(Strings.BotWebViewStartPermission2);
            if (markdown != null && markdown.Entities.Count == 1)
            {
                markdown.Entities[0].Type = new TextEntityTypeTextUrl(Strings.BotWebViewStartPermissionLink);
                TextBlockHelper.SetFormattedText(Message, markdown);
            }
            else
            {
                TextBlockHelper.SetMarkdown(Message, Strings.BotWebViewStartPermission2);
            }

            if (requestWriteAccess)
            {
                var label = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap
                };

                TextBlockHelper.SetMarkdown(label, string.Format(Strings.OpenUrlOption2, botUser.FirstName));

                AllowWriteAccess.Content = label;
                AllowWriteAccess.IsChecked = true;
                AllowWriteAccess.Visibility = Visibility.Visible;
            }

            PrimaryButtonText = Strings.Start;
            SecondaryButtonText = Strings.Cancel;
        }

        public bool IsWriteAccessAllowed => AllowWriteAccess.Visibility == Visibility.Visible && AllowWriteAccess.IsChecked == true;

        private void MoreInfo_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            _navigationService.NavigateToUser(_botUserId);
        }
    }
}
