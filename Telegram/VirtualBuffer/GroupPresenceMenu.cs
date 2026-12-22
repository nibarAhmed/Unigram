//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using Telegram.Common;
using Telegram.Controls.Media;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml.Controls;

namespace Telegram.VirtualBuffer
{
    internal static class GroupPresenceMenu
    {
        public static void CreateGroupPresenceItem(this MenuFlyout flyout, ISession session, Chat chat)
        {
            if (AppSettings.VirtualBufferEnabled && chat.Type is ChatTypeBasicGroup or ChatTypeSupergroup { IsChannel: false })
            {
                bool isOn = session.Settings.Notifications.IsPresenceAnnounced(chat.Id);

                flyout.CreateFlyoutItem(() => VirtualBufferHost.Current.ToggleGroupPresence(session, chat),
                    isOn ? Strings.VirtualBufferPresenceTurnOff : Strings.VirtualBufferPresenceTurnOn,
                    Icons.PersonCircleOnline);
            }
        }
    }
}
#endif
