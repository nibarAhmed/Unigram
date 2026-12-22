//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Collections.Generic;
using Telegram.Controls;
using Telegram.Navigation;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Telegram.VirtualBuffer
{
    internal sealed record MessageLink(string Text, string Url)
    {
        public override string ToString()
        {
            return string.Equals(Text, Url, StringComparison.OrdinalIgnoreCase) ? Url : $"{Text} ({Url})";
        }
    }

    public sealed partial class LinkPickerWindow : WindowContent
    {
        private readonly IReadOnlyList<MessageLink> _links;
        private readonly Action<MessageLink> _selected;
        private readonly Action _closed;

        internal LinkPickerWindow(WindowContext window, IReadOnlyList<MessageLink> links, Action<MessageLink> selected, Action closed)
            : base(window)
        {
            InitializeComponent();

            _links = links;
            _selected = selected;
            _closed = closed;

            foreach (var link in links)
            {
                ScrollingHost.Items.Add(link.ToString());
            }

            ScrollingHost.SelectedIndex = 0;
            PreviewKeyDown += OnPreviewKeyDown;
        }

        protected override UIElement TitleBarElement => TitleBarHandle;

        protected override void OnWindowClosed()
        {
            _closed();
        }

        private void OnListLoaded(object sender, RoutedEventArgs e)
        {
            (ScrollingHost.ContainerFromIndex(0) as Control ?? ScrollingHost).Focus(FocusState.Keyboard);
        }

        private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                Window.Close();
            }
        }

        private void OnItemClick(object sender, ItemClickEventArgs e)
        {
            var link = _links[ScrollingHost.Items.IndexOf(e.ClickedItem)];

            Window.Close();
            _selected(link);
        }
    }
}
#endif
