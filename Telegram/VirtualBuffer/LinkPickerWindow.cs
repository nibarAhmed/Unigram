//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Collections.Generic;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Telegram.Host;
using Telegram.Navigation;
using Telegram.VirtualBuffer.Core;
using Windows.Graphics;
using Windows.System;

namespace Telegram.VirtualBuffer
{
    internal sealed class LinkPickerWindow
    {
        private readonly Window _window;
        private readonly ListView _list;
        private readonly IReadOnlyList<ExtractedLink> _links;
        private readonly Action<ExtractedLink> _onSelected;
        private readonly Action _onClosed;
        private bool _closing;

        public LinkPickerWindow(
            IReadOnlyList<ExtractedLink> links,
            ElementTheme theme,
            Action<ExtractedLink> onSelected,
            Action onClosed)
        {
            _links = links;
            _onSelected = onSelected;
            _onClosed = onClosed;

            _window = new Window
            {
                Title = VirtualBufferStrings.LinkPickerTitle
            };

            _list = new ListView
            {
                SelectionMode = ListViewSelectionMode.Single,
                IsItemClickEnabled = true,
                Margin = new Thickness(12),
                RequestedTheme = theme
            };
            AutomationProperties.SetName(_list, VirtualBufferStrings.LinkPickerTitle);

            foreach (var link in links)
            {
                var label = string.Equals(link.DisplayText, link.TargetUrl, StringComparison.OrdinalIgnoreCase)
                    ? link.TargetUrl
                    : $"{link.DisplayText} ({link.TargetUrl})";
                _list.Items.Add(label);
            }

            if (_list.Items.Count > 0)
            {
                _list.SelectedIndex = 0;
            }

            _list.ItemClick += OnItemClick;
            _list.PreviewKeyDown += OnPreviewKeyDown;

            _window.Content = _list;
            _window.Closed += OnClosed;
            _window.AppWindow?.Resize(new SizeInt32(520, 320));
        }

        public void Show()
        {
            _window.Activate();
            Win32.SetForegroundWindow(WindowContext.GetWindowHandle(_window));
            _list.Focus(FocusState.Programmatic);
        }

        public void FocusExisting()
        {
            if (_closing)
            {
                return;
            }

            _window.Activate();
            Win32.SetForegroundWindow(WindowContext.GetWindowHandle(_window));
            _list.Focus(FocusState.Programmatic);
        }

        private void OnItemClick(object sender, ItemClickEventArgs e)
        {
            int index = _list.Items.IndexOf(e.ClickedItem);
            if (index >= 0 && index < _links.Count)
            {
                SelectAndClose(_links[index]);
            }
        }

        private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                CloseWindow();
            }
            else if (e.Key == VirtualKey.Enter && _list.SelectedIndex >= 0 && _list.SelectedIndex < _links.Count)
            {
                e.Handled = true;
                SelectAndClose(_links[_list.SelectedIndex]);
            }
        }

        private void SelectAndClose(ExtractedLink link)
        {
            CloseWindow();
            _onSelected?.Invoke(link);
        }

        private void CloseWindow()
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            _window.Close();
        }

        private void OnClosed(object sender, WindowEventArgs args)
        {
            _closing = true;
            _window.Closed -= OnClosed;
            _list.ItemClick -= OnItemClick;
            _list.PreviewKeyDown -= OnPreviewKeyDown;
            _onClosed?.Invoke();
        }
    }
}
#endif
