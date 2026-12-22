//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls.Cells;
using Telegram.Controls.Chats;
using Telegram.Navigation.Services;
using Telegram.Navigation;
using Telegram.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Profile
{
    public sealed partial class ProfileFilesTabPage : ProfileTabPage
    {
        private readonly PlaceholderListHandler _placeholders;

        public ProfileFilesTabPage()
        {
            InitializeComponent();
            _placeholders = new PlaceholderListHandler(ScrollingHost, UpdateContainer);
            ScrollingHost.RegisterPropertyChangedCallback(ListViewBase.SelectionModeProperty, OnCellSelectionModeChanged);
        }

        protected override void OnNavigatedTo(NavigatedEventArgs e)
        {
            base.OnNavigatedTo(e);

            if (!IsProfile)
            {
                ScrollingHost.Style = BootStrapper.Current.Resources["DefaultListViewStyle"] as Style;
                ScrollingHost.Padding = new Thickness(0);
                ScrollingHost.ItemContainerCornerRadius = new CornerRadius(0);
            }

            if (ViewModel.Files.Empty())
            {
                ScrollingHost.ItemContainerTransitions.Add(new EntranceThemeTransition { IsStaggeringEnabled = false });
            }
        }

        private void UpdateContainer(SelectorItem container, object item)
        {
            if (ViewModel == null || container.ContentTemplateRoot is not SharedFileCell cell)
            {
                return;
            }

            if (MediaMessage.FromItem(item) is MessageWithOwner message)
            {
                cell.UpdateMessage(ViewModel, message);
            }
            else
            {
                cell.Hide();
            }
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            try
            {
                if (args.InRecycleQueue || ViewModel == null)
                {
                    return;
                }
                else if (args.ItemContainer.ContentTemplateRoot is SharedFileCell)
                {
                    if (!IsProfile)
                    {
                        args.ItemContainer.BorderThickness = new Thickness(0);
                        args.ItemContainer.Background = TransparentBackground;
                    }

                    UpdateContainer(args.ItemContainer, args.Item);

                    if (args.ItemContainer is TableAccessibleChatListViewItem container)
                    {
                        container.EndPrepare();
                    }

                    args.Handled = true;
                }
            }
            catch (Exception ex)
            {
                Logger.Exception(ex);
            }
        }
    }
}
