//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.Views.Popups;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views
{
    public partial class InstantPageArgs
    {
        public InstantPageArgs(WebPageInstantView instantView, string url, string title = null)
        {
            InstantView = instantView;
            Url = url;
            Title = title;
        }

        public WebPageInstantView InstantView { get; }

        /// <summary>
        /// Null for a page that has no address, such as a local Markdown file.
        /// </summary>
        public string Url { get; set; }

        public string Title { get; }

        public override string ToString()
        {
            return Url ?? Title;
        }
    }

    public sealed partial class InstantPage : HostedPage, IPageBlockContext
    {
        public InstantViewModel ViewModel => DataContext as InstantViewModel;

        public ISettingsService Settings => ViewModel.Settings;

        public IEventAggregator Aggregator => ViewModel.Aggregator;

        private TextSelectionManager _textSelectionManager;

        public InstantPage()
        {
            _renderer = new PageBlockRenderer(this)
            {
                ParagraphSpacing = 8
            };

            InitializeComponent();
            Transition = PageTransition.None;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var scroll = ScrollingHost.GetScrollViewer();
            if (scroll != null)
            {
                scroll.ViewChanged += OnViewChanged;
                scroll.PointerWheelChanged += OnPointerWheelChanged;
            }

            // Selection across the whole page, driven by the shared manager: every text
            // block the renderer produces is a FormattedTextBlock (an ISelectableControl),
            // so the manager finds them itself and the page needs no per-block wiring.
            // Rooted at the list rather than the page so the header and footer chrome
            // stay outside the selection.
            _textSelectionManager ??= new TextSelectionManager(this, ScrollingHost.ItemsPanelRoot, handleContextMenu: true);

            _window = WindowContext.ForXamlRoot(this);

            if (_window != null)
            {
                _window.AcceleratorKeyActivated += OnAcceleratorKeyActivated;
            }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_window != null)
            {
                _window.AcceleratorKeyActivated -= OnAcceleratorKeyActivated;
                _window = null;
            }

            // Detach explicitly: the manager hooks the STATIC FocusManager events while a
            // selection is live, which would otherwise keep this page alive for the session.
            _textSelectionManager?.Detach();
            _textSelectionManager = null;
        }

        private WindowContext _window;

        private void OnAcceleratorKeyActivated(object sender, AcceleratorKeyActivatedEventArgs args)
        {
            if (args.Key == VirtualKey.Number0 && VirtualKeyModifiers.Control == WindowContext.KeyModifiers())
            {
                _zoomFactor = 7;
                ZoomingHost.ZoomFactor = 1.0;
                args.Handled = true;
            }
        }

        private void OnViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
        }

        protected override void OnNavigatedTo(NavigatedEventArgs e)
        {
            foreach (var item in ScrollingHost.Items)
            {
                if (item is UIElement element)
                {
                    _renderer.Release(element);
                }
            }

            ScrollingHost.Items.Clear();

            var args = e.Parameter as InstantPageArgs;
            if (args?.InstantView == null)
            {
                return;
            }

            if (args.Url == null)
            {
                Feedback.Visibility = Visibility.Collapsed;
                Header.FileName = args.Title;
            }

            Uri.TryCreate(args.Url, UriKind.Absolute, out Uri uri);
            ViewModel.ShareLink = uri;
            ViewModel.ShareTitle = args.Url;

            UpdateView(args.InstantView);

            Header.CanGoBack = Frame?.NavigationService?.CanGoBack is true;
            Header.CanGoForward = Frame?.NavigationService?.CanGoForward is true;
        }

        private WebPageInstantView _instantView;

        private void UpdateView(WebPageInstantView instantView)
        {
            _instantView = instantView;

            // The gallery is built from these when a medium is tapped, not collected here.
            ViewModel.Blocks = instantView.Blocks;

            ScrollingHost.FlowDirection = instantView.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

            if (instantView.ViewCount > 0)
            {
                ViewsLabel.Text = Locale.Declension(Strings.R.Views, instantView.ViewCount);
            }
            else
            {
                ViewsLabel.Text = string.Empty;
            }

            PageBlock previousBlock = null;
            FrameworkElement previousElement = null;
            FrameworkElement firstElement = null;
            foreach (var block in instantView.Blocks)
            {
                var element = _renderer.ProcessBlock(block);
                if (element != null)
                {
                    var margin = _renderer.MarginForBlock(previousBlock, block);
                    var invisible = PageBlockRenderer.IsInvisible(block);

                    // Away from the header, which only a cover touches.
                    if (previousBlock == null && !invisible)
                    {
                        margin.Top = block is PageBlockCover ? 0 : 12;
                    }

                    element.Margin = margin;

                    // How a tapped medium finds the block it came from — the delegate
                    // walks up from the tapped control until it hits a Tag like this.
                    element.Tag = block;

                    ScrollingHost.Items.Add(element);

                    if (!invisible)
                    {
                        previousBlock = block;
                    }

                    firstElement ??= element;
                    previousElement = element;
                }
            }

            if (firstElement != null)
            {
                firstElement.Loaded += (s, args) =>
                {
                    if (ViewModel.ShareLink?.Fragment?.Length > 0)
                    {
                        Hyperlink_Click(new RichTextAnchorLink { AnchorName = ViewModel.ShareLink.Fragment.TrimStart('#') });
                    }
                };
            }

            if (previousElement != null)
            {
                previousElement.Margin = new Thickness(previousElement.Margin.Left, previousElement.Margin.Top, previousElement.Margin.Right, previousElement.Margin.Bottom + 24);
            }
        }


        // Every block becomes XAML through the shared renderer — the same one the
        // rich-message bubble uses. This page only decides how the results are hosted
        // (one virtualized list item per top-level block) and what a link does.
        private readonly PageBlockRenderer _renderer;

        #region IPageBlockContext

        IClientService IPageBlockContext.ClientService => ViewModel.ClientService;

        // An instant view is never translated in place.
        bool IPageBlockContext.IsSkeletonVisible => false;

        MessageViewModel IPageBlockContext.CreateMessage(long id, MessageContent content)
        {
            return ViewModel.CreateMessage(new Message { Id = id, Content = content, SchedulingState = new MessageSchedulingStateSendWhenOnline() });
        }

        void IPageBlockContext.TextEntityClick(TextEntityClickEventArgs args)
        {
            if (args.Type is TextEntityTypeTextUrl textUrl)
            {
                Hyperlink_Click(new RichTextUrl(null, textUrl.Url, false));
            }
            else if (args.Type is TextEntityTypeUrl && args.Text != null)
            {
                // An auto-detected url carries no payload — the covered text is the url.
                Hyperlink_Click(new RichTextUrl(null, args.Text, false));
            }
        }

        void IPageBlockContext.OpenUrl(string url)
        {
            // is_cached: a related article is part of this page's set, so prefer opening
            // it as an instant view rather than handing it to the browser.
            Hyperlink_Click(new RichTextUrl(null, url, true));
        }

        void IPageBlockContext.OpenInlineButton(InlineButton button)
        {
            // A page has no message behind it, so the types that answer *to a message*
            // (callback, login-url, switch-inline, buy, user) have nothing to answer
            // against. Better inert than firing a query that can't be attributed.
            switch (button.Type)
            {
                case InlineKeyboardButtonTypeUrl url:
                    if (MessageHelper.TryCreateUri(url.Url, out Uri uri))
                    {
                        OpenUrl(uri);
                    }
                    break;
                case InlineKeyboardButtonTypeWebApp webApp:
                    if (MessageHelper.TryCreateUri(webApp.Url, out Uri webAppUri))
                    {
                        OpenUrl(webAppUri);
                    }
                    break;
                case InlineKeyboardButtonTypeCopyText copyText:
                    MessageHelper.CopyText(XamlRoot, copyText.Text);
                    break;
            }
        }

        #endregion

        private async void Hyperlink_Click(RichTextAnchorLink anchorLinkText)
        {
            if (string.IsNullOrEmpty(anchorLinkText.AnchorName))
            {
                ScrollingHost.ScrollToTop();
            }
            else if (_renderer.TryGetAnchor(anchorLinkText.AnchorName, out Border anchor))
            {
                await ScrollingHost.ScrollToItem2(anchor, VerticalAlignment.Top);
            }
        }

        private async void Hyperlink_Click(RichTextUrl urlText)
        {
            ViewModel.IsLoading = true;

            var response = await ViewModel.ClientService.SendAsync(new GetWebPageInstantView(urlText.Url, false));
            if (response is WebPageInstantView instantView)
            {
                ViewModel.IsLoading = false;
                ViewModel.NavigationService.Navigate(typeof(InstantPage), new InstantPageArgs(instantView, urlText.Url));
            }
            else if (MessageHelper.TryCreateUri(urlText.Url, out Uri url))
            {
                ViewModel.IsLoading = false;
                OpenUrl(url);
            }
        }

        private async void OpenUrl(Uri url)
        {
            if (MessageHelper.IsTelegramUrl(url))
            {
                var clientService = ViewModel.ClientService;
                ByNavigation(navigation => MessageHelper.OpenTelegramUrl(clientService, navigation, url));
            }
            else
            {
                // System.Uri accepts hosts the WinRT Uri it is converted to rejects, such as the
                // non-ASCII file name a relative link becomes once TryCreateUri prepends https://.
                try
                {
                    await Launcher.LaunchUriAsync(url);
                }
                catch { }
            }
        }

        private async void ByNavigation(Action<INavigationService> action)
        {
            var window = await WindowContext.SwitchToMainAsync();
            window?.Dispatcher.Dispatch(() => action(window.GetNavigationService()));
        }

        private void Hyperlink_Click(RichTextPhoneNumber phoneNumber)
        {

        }

        private void Header_GoBackClicked(object sender, RoutedEventArgs e)
        {
            Frame?.NavigationService?.GoBack();
        }

        private void Header_GoForwardClicked(object sender, RoutedEventArgs e)
        {
            Frame?.NavigationService?.GoForward();
        }

        private void Feedback_Click(object sender, RoutedEventArgs e)
        {
            var viewModel = ViewModel;
            ByNavigation(navigation => viewModel.Feedback(navigation));
        }

        private void Share_Click(object sender, RoutedEventArgs e)
        {
            var link = ViewModel.ShareLink;
            if (link == null)
            {
                return;
            }

            this.ShowPopup(ViewModel.Session, new ChooseChatsPopup(), new ChooseChatsConfigurationPostLink(new HttpUrl(link.ToString())));
        }

        private void Browser_Click(object sender, RoutedEventArgs e)
        {
            var link = ViewModel.ShareLink;
            if (link == null)
            {
                return;
            }

            MessageHelper.OpenUrl(null, null, link.ToString());
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            var link = ViewModel.ShareLink;
            if (link == null)
            {
                return;
            }

            MessageHelper.CopyLink(XamlRoot, link.ToString());
        }

        private int _zoomFactor = 7;
        private readonly double[] _zoomFactors = new double[]
        {
            100d / 25,
            100d / 33,
            100d / 50,
            100d / 67,
            100d / 75,
            100d / 80,
            100d / 90,
            100d / 100,
            100d / 110,
            100d / 125,
            100d / 150,
            100d / 175,
            100d / 200,
            100d / 250,
            100d / 300,
            100d / 400,
            100d / 500
        };

        private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            var modifiers = WindowContext.KeyModifiers();
            if (modifiers == VirtualKeyModifiers.Control)
            {
                var pointer = e.GetCurrentPoint(this);
                var zoom = ZoomingHost.ZoomFactor;
                var delta = pointer.Properties.MouseWheelDelta > 0 ? 1 : -1;

                var index = _zoomFactor + delta;
                if (index >= 0 && index < _zoomFactors.Length)
                {
                    _zoomFactor = index;
                    ZoomingHost.ZoomFactor = _zoomFactors[index];
                }

                e.Handled = true;
            }
        }
    }
}
