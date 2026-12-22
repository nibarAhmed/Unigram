//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace Telegram.Common
{
    /// <summary>
    /// A source that hands out placeholders and fills those same objects once their data arrives.
    /// </summary>
    /// <remarks>
    /// A placeholder is never reported as replaced. The panel answers that by asking the app for a
    /// container halfway through its own change, and merely entering the handler can wait with the
    /// message pump running. A layout pass that gets in there leaves the panel's indexes out of
    /// step with its children, and the next one crashes.
    /// </remarks>
    public interface IPlaceholderSource
    {
        /// <summary>
        /// Raised with the index of an item that has been filled.
        /// </summary>
        event Action<int> ItemLoaded;
    }

    /// <summary>
    /// Draws a list's containers again when the <see cref="IPlaceholderSource"/> it shows fills their items.
    /// </summary>
    public partial class PlaceholderListHandler
    {
        private readonly ListViewBase _listView;
        private readonly Action<SelectorItem, object> _update;

        private IPlaceholderSource _source;

        public PlaceholderListHandler(ListViewBase listView, Action<SelectorItem, object> update)
        {
            _listView = listView;
            _update = update;

            _listView.RegisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, OnItemsSourceChanged);
            UpdateSource();
        }

        private void OnItemsSourceChanged(DependencyObject sender, DependencyProperty dp)
        {
            UpdateSource();
        }

        private void UpdateSource()
        {
            var source = _listView.ItemsSource as IPlaceholderSource;
            if (source == _source)
            {
                return;
            }

            if (_source != null)
            {
                _source.ItemLoaded -= OnItemLoaded;
            }

            _source = source;

            if (_source != null)
            {
                _source.ItemLoaded += OnItemLoaded;
            }
        }

        private void OnItemLoaded(int index)
        {
            try
            {
                // Not realized: it is drawn with its data when the list reaches it.
                if (_listView.ContainerFromIndex(index) is SelectorItem container)
                {
                    _update(container, _listView.ItemFromContainer(container));
                }
            }
            catch (Exception ex)
            {
                Logger.Exception(ex);
            }
        }
    }
}
