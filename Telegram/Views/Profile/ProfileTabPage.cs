//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Chats;
using Telegram.Controls.Media;
using Telegram.Navigation.Services;
using Telegram.Navigation;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Profile;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Profile
{
    public partial class ProfileTabPage : NavigationPage, INavigablePage
    {
        public MediaTabsViewModelBase ViewModel
        {
            get
            {
                try
                {
                    return DataContext as MediaTabsViewModelBase;
                }
                catch
                {
                    return null;
                }
            }
        }

        public bool IsProfile { get; private set; }

        public ProfileTabPage()
        {
            Connected += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            ScrollingHost.ItemsSource = _itemsSource;
        }

        private object _itemsSource;
        public object ItemsSource
        {
            get => ScrollingHost.ItemsSource;
            set
            {
                if (IsConnected)
                {
                    ScrollingHost.ItemsSource = value;
                }
                else
                {
                    _itemsSource = value;
                }
            }
        }

        protected override void OnNavigatedTo(NavigatedEventArgs e)
        {
            IsProfile = DataContext is ProfileViewModel;
        }

        protected override void OnNavigatedFrom(NavigatedEventArgs e)
        {
            ScrollingHost.ItemsSource = null;
        }

        public void OnBackRequested(BackRequestedRoutedEventArgs args)
        {
            if (ViewModel?.SelectedItems.Count > 0)
            {
                ViewModel.UnselectMessages();
                args.Handled = true;
            }
            else if (DataContext is ProfileStoriesTabViewModel stories && stories.SelectedItems.Count > 0)
            {
                stories.UnselectStories();
                args.Handled = true;
            }
        }

        private void Message_DragStarting(UIElement sender, DragStartingEventArgs args)
        {
            MessageHelper.DragStarting(sender, GetMessage(sender), args);
        }

        private MessageWithOwner GetMessage(UIElement container)
        {
            return MediaMessage.FromItem(ScrollingHost.ItemFromContainer(container));
        }

        #region Context menu

        private async void Message_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            var message = GetMessage(sender);
            if (message == null)
            {
                return;
            }

            var flyout = new MenuFlyout();

            var selected = ViewModel.SelectedItems;
            if (selected.Count > 0)
            {
                if (selected.Contains(message))
                {
                    flyout.CreateFlyoutItem(ViewModel.ForwardSelectedMessages, Strings.ForwardSelected, Icons.Share);

                    //if (chat.CanBeReported)
                    //{
                    //    flyout.CreateFlyoutItem(ViewModel.MessagesReportCommand, "Report Selected", Icons.ShieldError);
                    //}

                    flyout.CreateFlyoutItem(ViewModel.DeleteSelectedMessages, Strings.DeleteSelected, Icons.Delete, destructive: true);
                    flyout.CreateFlyoutItem(ViewModel.UnselectMessages, Strings.ClearSelection);
                    //flyout.CreateFlyoutSeparator();
                    //flyout.CreateFlyoutItem(ViewModel.MessagesCopyCommand, "Copy Selected as Text", Icons.DocumentCopy);
                }
                else
                {
                    flyout.CreateFlyoutItem(MessageSelect_Loaded, ViewModel.SelectMessage, message, Strings.Select, Icons.CheckmarkCircle);
                }
            }
            else
            {
                var properties = await message.ClientService.SendAsync(new GetMessageProperties(message.ChatId, message.Id)) as MessageProperties;
                if (properties == null || ViewModel == null)
                {
                    return;
                }

                flyout.CreateFlyoutItem(MessageView_Loaded, ViewModel.ViewMessage, message, Strings.ShowInChat2, Icons.ChatEmpty);

                if (MessageDelete_Loaded(message, properties))
                {
                    flyout.CreateFlyoutItem(ViewModel.DeleteMessage, message, Strings.Delete, Icons.Delete, destructive: true);
                }

                if (MessageForward_Loaded(message, properties))
                {
                    flyout.CreateFlyoutItem(ViewModel.ForwardMessage, message, Strings.Forward, Icons.Share);
                }

                flyout.CreateFlyoutItem(MessageSelect_Loaded, ViewModel.SelectMessage, message, Strings.Select, Icons.CheckmarkCircle);

                var files = new MessageFileActions(message, XamlRoot, ViewModel.StorageService);
                files.CreateCopyItems(flyout);
                files.CreateFileItems(flyout);
            }

            flyout.ShowAt(sender, args);
        }

        private bool MessageView_Loaded(MessageWithOwner message)
        {
            return true;
        }

        private bool MessageDelete_Loaded(MessageWithOwner message, MessageProperties properties)
        {
            return properties.CanBeDeletedOnlyForSelf || properties.CanBeDeletedForAllUsers;
        }

        private bool MessageForward_Loaded(MessageWithOwner message, MessageProperties properties)
        {
            return properties.CanBeForwarded;
        }

        private bool MessageSelect_Loaded(MessageWithOwner message)
        {
            return true;
        }

        #endregion

        protected virtual void OnChoosingItemContainer(ListViewBase sender, ChoosingItemContainerEventArgs args)
        {
            if (args.ItemContainer == null)
            {
                if (sender is ListView)
                {
                    args.ItemContainer = new TableAccessibleChatListViewItem(sender);
                }
                else
                {
                    args.ItemContainer = new ChatGridViewItem(sender);
                }

                args.ItemContainer.Style = sender.ItemContainerStyle;
                args.ItemContainer.ContentTemplate = sender.ItemTemplate;

                if (args.Item is MessageWithOwner or null)
                {
                    args.ItemContainer.ContextRequested += Message_ContextRequested;

                    // A list's cells are file buttons that start their own drag.
                    if (args.ItemContainer is ChatGridViewItem)
                    {
                        args.ItemContainer.CanDrag = true;
                        args.ItemContainer.DragStarting += Message_DragStarting;
                    }
                }
            }

            if (sender.ItemTemplateSelector != null)
            {
                args.ItemContainer.ContentTemplate = sender.ItemTemplateSelector.SelectTemplate(args.Item, args.ItemContainer);
            }

            if (args.ItemContainer is TableAccessibleChatListViewItem container)
            {
                container.BeginPrepare();
            }

            args.IsContainerPrepared = true;
        }

        // The cell takes pointer presses itself, so an item click comes from the keyboard, a gamepad
        // or UI Automation, and does what clicking the cell does.
        protected void OnCellItemClick(object sender, ItemClickEventArgs e)
        {
            // The cell still holds the message it showed before.
            if (e.ClickedItem is MediaMessage { IsLoaded: false })
            {
                return;
            }

            if (ScrollingHost.ContainerFromItem(e.ClickedItem) is SelectorItem { ContentTemplateRoot: ButtonBase { IsEnabled: true } button }
                && FrameworkElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Invoke) is IInvokeProvider provider)
            {
                provider.Invoke();
            }
        }

        // Rows learn of the mode with their selection, so the ones whose selection did not change
        // are told here.
        protected void OnCellSelectionModeChanged(DependencyObject sender, DependencyProperty dp)
        {
            ScrollingHost.ForEach(UpdateSelection);
        }

        private static void UpdateSelection(SelectorItem container)
        {
            if (container is TableAccessibleChatListViewItem item)
            {
                item.UpdateSelection(false);
            }
        }

        [ThreadStatic]
        private static SolidColorBrush t_transparent;

        // A cell that stops taking input while the list is selecting leaves the press to its row,
        // which is only hit-testable with a background.
        protected static SolidColorBrush TransparentBackground => t_transparent ??= new SolidColorBrush(Colors.Transparent);

        private ListViewBase _scrollingHost;
        public ListViewBase ScrollingHost => _scrollingHost ??= FindName(nameof(ScrollingHost)) as ListViewBase;

        private FrameworkElement _header;
        public FrameworkElement Header => _header ??= FindName(nameof(Header)) as FrameworkElement;

        public virtual double HeaderHeight
        {
            get => Header.Height;
            set => Header.Height = value;
        }
    }
}
