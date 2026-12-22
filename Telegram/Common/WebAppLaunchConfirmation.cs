//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Threading.Tasks;
using Telegram.Controls;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.UI.Xaml.Controls;

namespace Telegram.Common
{
    public enum WebAppLaunchOrigin
    {
        // The chat list's and search's "Open" buttons: the user picked the app itself.
        Shortcut,
        // The profile's "Open App" button, under which the profile states the terms.
        Profile,
        MenuButton,
        Link,
        // A text URL whose visible text is not the link.
        HiddenLink
    }

    public enum WebAppLaunchConsent
    {
        Cancelled,
        Allowed,
        AllowedToWrite
    }

    public static class WebAppLaunchConfirmation
    {
        // The launch confirmation is shown before a bot's first mini app, and is remembered per
        // account. Whitelisted bots never show it, unless force is set for a hidden link.
        public static async Task<bool> ConfirmAsync(IClientService clientService, INavigationService navigation, User botUser, bool force = false)
        {
            if (!force && IsTrusted(clientService, botUser.Id))
            {
                return true;
            }

            var consent = await ShowAsync(clientService, navigation, botUser, false);
            return consent != WebAppLaunchConsent.Cancelled;
        }

        // A t.me/bot/app link asks only while the server reports the app as never opened by the
        // user (foundWebApp.skip_confirmation is !botApp.inactive), or when the link was hidden.
        public static Task<WebAppLaunchConsent> ConfirmLinkAsync(IClientService clientService, INavigationService navigation, User botUser, FoundWebApp foundWebApp, WebAppLaunchOrigin origin)
        {
            var ask = !foundWebApp.SkipConfirmation
                || origin == WebAppLaunchOrigin.HiddenLink
                || (origin == WebAppLaunchOrigin.MenuButton && !IsTrusted(clientService, botUser.Id));

            if (ask)
            {
                return ShowAsync(clientService, navigation, botUser, foundWebApp.RequestWriteAccess);
            }

            return Task.FromResult(WebAppLaunchConsent.Allowed);
        }

        // The Terms of Use disclaimer replaces the launch confirmation for bots that belong in the
        // attachment and side menus: accepting it adds the bot to them.
        public static async Task<bool> AcceptTermsAsync(IClientService clientService, INavigationService navigation, long botUserId)
        {
            var textBlock = new TextBlock();

            var markdown = ClientEx.ParseMarkdown(Strings.BotWebAppDisclaimerCheck);
            if (markdown != null && markdown.Entities.Count == 1)
            {
                markdown.Entities[0].Type = new TextEntityTypeTextUrl(Strings.WebAppDisclaimerUrl);
                TextBlockHelper.SetFormattedText(textBlock, markdown);
            }
            else
            {
                textBlock.Text = Strings.BotWebAppDisclaimerCheck;
            }

            var popup = new MessagePopup
            {
                Title = Strings.TermsOfUse,
                Message = Strings.BotWebAppDisclaimerSubtitle,
                CheckBoxLabel = textBlock,
                PrimaryButtonText = Strings.Continue,
                SecondaryButtonText = Strings.Cancel,
                IsCheckedRequired = true
            };

            var confirm = await navigation.ShowPopupAsync(popup);
            if (confirm != ModalPopupResult.Primary)
            {
                return false;
            }

            await clientService.SendAsync(new ToggleBotIsAddedToAttachmentMenu(botUserId, true, true));

            SetTrusted(clientService, botUserId);
            return true;
        }

        public static void SetTrusted(IClientService clientService, long botUserId)
        {
            clientService.Session.Resolve<ISettingsService>().SetWebAppTrusted(botUserId);
        }

        private static bool IsTrusted(IClientService clientService, long botUserId)
        {
            return clientService.Session.Resolve<ISettingsService>().IsWebAppTrusted(botUserId)
                || IsWhitelisted(clientService, botUserId);
        }

        private static bool IsWhitelisted(IClientService clientService, long botUserId)
        {
            var whitelisted = clientService.Config.GetNamedArray("whitelisted_bots");
            if (whitelisted == null)
            {
                return false;
            }

            foreach (var value in whitelisted.Values)
            {
                if (value is JsonValueNumber number && (long)number.Value == botUserId)
                {
                    return true;
                }
            }

            return false;
        }

        private static async Task<WebAppLaunchConsent> ShowAsync(IClientService clientService, INavigationService navigation, User botUser, bool requestWriteAccess)
        {
            var popup = new WebAppLaunchPopup(clientService, navigation, botUser, requestWriteAccess);

            var confirm = await navigation.ShowPopupAsync(popup);
            if (confirm != ModalPopupResult.Primary)
            {
                return WebAppLaunchConsent.Cancelled;
            }

            SetTrusted(clientService, botUser.Id);
            return popup.IsWriteAccessAllowed ? WebAppLaunchConsent.AllowedToWrite : WebAppLaunchConsent.Allowed;
        }
    }
}
