//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Telegram.Common;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Data;

namespace Telegram.Collections
{
    /// <summary>
    /// A grouped list whose items are produced on demand, group by group, for a grouped
    /// <c>ListViewBase</c> bound to it directly. Nothing is built up front: the panel reads each
    /// group's size, and an item only when it is realized.
    /// </summary>
    /// <remarks>
    /// The events follow rules the panel enforces by failing fast, each of which was hit:
    /// <list type="bullet">
    /// <item>every event leaves the flat count, every group's count and the groups consistent with
    /// it. CsWinRT's vector adapter checks each index against <c>Count</c>, so the trailing count
    /// XAML's own grouped view raises with is E_BOUNDS here;</item>
    /// <item>a group is never reported as changed: <c>ItemChanged</c> on <c>CollectionGroups</c>
    /// fails fast inside the panel. A header that changes goes out as a removal and an insertion;</item>
    /// <item>an item is never reported as changed either, for the reason
    /// <see cref="IPlaceholderSource"/> gives. It is filled, and <see cref="ItemLoaded"/> raised;</item>
    /// <item>nothing is raised once <see cref="Detach"/> has been called, because a change reaching a
    /// list that is tearing down is a crash.</item>
    /// </list>
    /// Groups learn they are in range, or have left it, at most every <see cref="TrackingDelay"/>
    /// while the ranges change, never from inside layout.
    /// UI thread only.
    /// </remarks>
    public sealed partial class GroupedItemsView : VirtualVector, ICollectionView, IItemsRangeInfo, ISupportIncrementalLoading, IPlaceholderSource
    {
        private readonly List<ItemsGroup> _groups = new();
        private readonly GroupsVector _groupsVector;

        private int _count;
        private int _lastGroup;
        private bool _detached;

        // The panel's tracked ranges, copied out of the call: the visible range, the cache around
        // it and the focused item, overlapping.
        private int[] _trackedFirst = new int[4];
        private int[] _trackedLast = new int[4];
        private int _trackedCount;

        private int _visibleFirst = -1;
        private int _visibleLast = -1;

        // A throttle, never restarted, so a list scrolling fast fills in as it goes. A group the
        // list only flies past between two ticks is never told.
        private static readonly TimeSpan TrackingDelay = TimeSpan.FromMilliseconds(20);
        private DispatcherTimer _trackingTimer;

        // The groups in range at the last tick, so the ones that have left it can be told.
        private readonly List<ItemsGroup> _inRange = new();
        private int _tick;

        private const int EmptyLoadLimit = 3;

        private Task<LoadMoreItemsResult> _loading;
        private bool _hasMoreItems;
        private int _emptyLoads;

        public GroupedItemsView()
        {
            _groupsVector = new GroupsVector(_groups);
        }

        public GroupedItemsView(IEnumerable<ItemsGroup> groups)
            : this()
        {
            foreach (var group in groups)
            {
                Attach(group);
                _groups.Add(group);
            }

            Recount(0);
        }

        public IReadOnlyList<ItemsGroup> Groups => _groups;

        public bool IsDetached => _detached;

        public event Action<int> ItemLoaded;

        public override int Count => _count;

        protected override object GetAt(int index)
        {
            var group = _groups[FindGroupIndex(index)];
            return group.GetItemAt(index - group.Offset);
        }

        public override int IndexOf(object item)
        {
            for (int i = 0; i < _groups.Count; i++)
            {
                var group = _groups[i];
                var index = group.IndexOfItemAt(item);

                if (index >= 0)
                {
                    return group.Offset + index;
                }
            }

            return -1;
        }

        /// <summary>
        /// The index of the group holding the item at a flat index.
        /// </summary>
        public int FindGroupIndex(int index)
        {
            if (_lastGroup < _groups.Count)
            {
                var last = _groups[_lastGroup];
                if (index >= last.Offset && index < last.Offset + last.Count)
                {
                    return _lastGroup;
                }
            }

            // The last group starting at or before the index. An empty group shares its offset with
            // the one after it, so this lands on the group that holds the item.
            int left = 0, right = _groups.Count - 1, result = 0;

            while (left <= right)
            {
                var mid = left + (right - left) / 2;
                if (_groups[mid].Offset <= index)
                {
                    result = mid;
                    left = mid + 1;
                }
                else
                {
                    right = mid - 1;
                }
            }

            _lastGroup = result;
            return result;
        }

        private void Recount(int from)
        {
            var offset = 0;
            if (from > 0)
            {
                var previous = _groups[from - 1];
                offset = previous.Offset + previous.Count;
            }

            for (int i = from; i < _groups.Count; i++)
            {
                _groups[i].Offset = offset;
                offset += _groups[i].Count;
            }

            _count = offset;
        }

        private void Attach(ItemsGroup group)
        {
            if (group.Owner != null)
            {
                throw new InvalidOperationException("The group already belongs to a view");
            }

            group.Owner = this;
        }

        #region Groups

        public void AddGroup(ItemsGroup group)
        {
            InsertGroup(_groups.Count, group);
        }

        public void InsertGroup(int index, ItemsGroup group)
        {
            Attach(group);

            // The group goes in empty, and then a flat Reset carrying the group's index, which the
            // panel takes as a reset of that group alone.
            var count = group.Count;
            group.Count = 0;

            _groups.Insert(index, group);
            Recount(index);
            _groupsVector.Raise(_detached, CollectionChange.ItemInserted, index);

            if (count > 0)
            {
                group.Count = count;
                Recount(index);
                Raise(CollectionChange.Reset, index);
            }

            ScheduleTracking();
        }

        public bool RemoveGroup(ItemsGroup group)
        {
            var index = _groups.IndexOf(group);
            if (index < 0)
            {
                return false;
            }

            RemoveGroupAt(index);
            return true;
        }

        public void RemoveGroupAt(int index)
        {
            var group = _groups[index];

            // The reverse of InsertGroup: the group is emptied first, so its removal takes no items with it.
            var count = group.Count;
            if (count > 0)
            {
                group.Count = 0;
                Recount(index);
                Raise(CollectionChange.Reset, index);
            }

            _groups.RemoveAt(index);
            Recount(index);
            _groupsVector.Raise(_detached, CollectionChange.ItemRemoved, index);

            group.Count = count;
            group.Owner = null;

            _lastGroup = 0;
            ScheduleTracking();
        }

        public void MoveGroup(int oldIndex, int newIndex)
        {
            if (oldIndex == newIndex)
            {
                return;
            }

            var group = _groups[oldIndex];
            RemoveGroupAt(oldIndex);
            InsertGroup(newIndex, group);
        }

        /// <summary>
        /// Takes a group out and puts it back, for a header that has changed. The panel cannot be
        /// told about a group in place.
        /// </summary>
        public void RefreshGroup(ItemsGroup group)
        {
            var index = _groups.IndexOf(group);
            if (index >= 0)
            {
                RemoveGroupAt(index);
                InsertGroup(index, group);
            }
        }

        /// <summary>
        /// Replaces every group at once. Every container is dropped, so this is for a list whose
        /// contents changed wholesale, not for an edit.
        /// </summary>
        public void ReplaceGroups(IEnumerable<ItemsGroup> groups)
        {
            foreach (var group in _groups)
            {
                group.Owner = null;
            }

            _groups.Clear();

            foreach (var group in groups)
            {
                Attach(group);
                _groups.Add(group);
            }

            Recount(0);
            _lastGroup = 0;

            // The groups first: a groups Reset is what makes the panel read the flat Reset that
            // follows as the whole list, rather than as a reset of group 0.
            _groupsVector.Raise(_detached, CollectionChange.Reset, 0);
            Raise(CollectionChange.Reset, 0);

            ScheduleTracking();
        }

        /// <summary>
        /// Stops every notification. The list is about to let go of this view, or already has; from
        /// here on changes are applied and nothing is raised. Groups are told, to drop work in flight.
        /// </summary>
        public void Detach()
        {
            if (_detached)
            {
                return;
            }

            _detached = true;
            _trackedCount = 0;

            foreach (var group in _inRange)
            {
                group.IsInRange = false;
            }

            _inRange.Clear();

            if (_trackingTimer != null)
            {
                _trackingTimer.Tick -= OnTrackingTick;
                _trackingTimer.Stop();
                _trackingTimer = null;
            }

            foreach (var group in _groups)
            {
                group.NotifyDetached();
            }
        }

        #endregion

        #region Group contents, called by ItemsGroup

        internal void OnGroupReset(ItemsGroup group, int count)
        {
            var index = _groups.IndexOf(group);

            group.Count = count;
            Recount(index);
            Raise(CollectionChange.Reset, index);

            ScheduleTracking();
        }

        internal void OnGroupAppended(ItemsGroup group, int count)
        {
            var index = _groups.IndexOf(group);

            // One item per event, the counts growing with each, so no event names an index
            // the view does not have yet.
            for (int i = group.Count; i < count; i++)
            {
                group.Count = i + 1;
                Recount(index);
                Raise(CollectionChange.ItemInserted, group.Offset + i);
            }

            ScheduleTracking();
        }

        internal void OnGroupItemsLoaded(ItemsGroup group)
        {
            if (_detached)
            {
                return;
            }

            var start = group.Offset;
            var end = group.Offset + group.Count - 1;

            // Only what the list holds needs drawing: anything else is read when it is reached.
            for (int i = 0; i < _trackedCount; i++)
            {
                var first = Math.Max(_trackedFirst[i], start);
                var last = Math.Min(_trackedLast[i], end);

                for (int index = first; index <= last; index++)
                {
                    if (!IsTrackedBefore(index, i))
                    {
                        ItemLoaded?.Invoke(index);
                    }
                }
            }
        }

        private bool IsTrackedBefore(int index, int range)
        {
            for (int i = 0; i < range; i++)
            {
                if (index >= _trackedFirst[i] && index <= _trackedLast[i])
                {
                    return true;
                }
            }

            return false;
        }

        private void Raise(CollectionChange change, int index)
        {
            Raise(_detached, change, index);
        }

        #endregion

        #region IItemsRangeInfo

        public void RangesChanged(ItemIndexRange visibleRange, IReadOnlyList<ItemIndexRange> trackedItems)
        {
            // The list goes on reporting ranges here after its items come from elsewhere, as they do
            // while searching, and those are the other source's indexes. It stops listening for
            // changes when it lets go of this one.
            if (_detached || !HasListeners)
            {
                return;
            }

            var count = trackedItems.Count;
            var changed = count != _trackedCount;

            if (count > _trackedFirst.Length)
            {
                _trackedFirst = new int[count];
                _trackedLast = new int[count];
            }

            for (int i = 0; i < count; i++)
            {
                var range = trackedItems[i];
                var first = range.FirstIndex;
                var last = range.LastIndex;

                changed |= _trackedFirst[i] != first || _trackedLast[i] != last;

                _trackedFirst[i] = first;
                _trackedLast[i] = last;
            }

            _trackedCount = count;

            changed |= visibleRange.FirstIndex != _visibleFirst || visibleRange.LastIndex != _visibleLast;

            _visibleFirst = visibleRange.FirstIndex;
            _visibleLast = visibleRange.LastIndex;

            if (changed)
            {
                ScheduleTracking();
            }
        }

        // Also after any change to the groups' sizes or order: the same flat ranges then cover other
        // groups, and the panel need not report them again.
        private void ScheduleTracking()
        {
            if (_detached || _trackedCount == 0)
            {
                return;
            }

            if (_trackingTimer == null)
            {
                _trackingTimer = new DispatcherTimer { Interval = TrackingDelay };
                _trackingTimer.Tick += OnTrackingTick;
            }

            if (!_trackingTimer.IsEnabled)
            {
                _trackingTimer.Start();
            }
        }

        private void OnTrackingTick(object sender, object e)
        {
            _trackingTimer?.Stop();

            if (_detached)
            {
                return;
            }

            var tick = ++_tick;

            for (int i = 0; i < _trackedCount; i++)
            {
                var first = _trackedFirst[i];
                var last = Math.Min(_trackedLast[i], _count - 1);

                if (first < 0 || first > last)
                {
                    continue;
                }

                // An empty group in range is reached too: it shares its offset with the next one.
                for (int j = FindGroupIndex(first); j < _groups.Count && _groups[j].Offset <= last; j++)
                {
                    var group = _groups[j];
                    if (!group.IsInRange)
                    {
                        group.IsInRange = true;
                        _inRange.Add(group);
                    }

                    group.InRangeTick = tick;
                    group.Track();
                }
            }

            // A group removed from the view has left the range too.
            var kept = 0;

            for (int i = 0; i < _inRange.Count; i++)
            {
                var group = _inRange[i];
                if (group.InRangeTick == tick && group.Owner == this)
                {
                    _inRange[kept++] = group;
                }
                else
                {
                    group.IsInRange = false;
                    group.Untrack();
                }
            }

            _inRange.RemoveRange(kept, _inRange.Count - kept);
        }

        // XAML may call this when the view stops being the ItemsSource, and the drawers swap views
        // in and out of the same list, so it is not the end of the view. Detach is.
        public void Dispose()
        {
        }

        #endregion

        #region ICollectionView

        public IObservableVector<object> CollectionGroups => _groupsVector;

        public object CurrentItem => null;

        public int CurrentPosition => -1;

        public bool IsCurrentAfterLast => false;

        public bool IsCurrentBeforeFirst => true;

        // Never raised. Field-like because explicit accessors don't have one shape: on UWP a WinRT
        // event's add returns a registration token.
#pragma warning disable CS0067
        public event EventHandler<object> CurrentChanged;

        public event CurrentChangingEventHandler CurrentChanging;
#pragma warning restore CS0067

        public bool MoveCurrentTo(object item) => false;

        public bool MoveCurrentToPosition(int index) => false;

        public bool MoveCurrentToFirst() => false;

        public bool MoveCurrentToLast() => false;

        public bool MoveCurrentToNext() => false;

        public bool MoveCurrentToPrevious() => false;

        #endregion

        #region ISupportIncrementalLoading

        /// <summary>
        /// Where further items come from, for a list that pages. It adds them to its groups itself
        /// and sets <see cref="HasMoreItems"/>; the view only makes sure one load runs at a time.
        /// </summary>
        public IIncrementalCollectionOwner Loader { get; set; }

        public bool HasMoreItems
        {
            get => _hasMoreItems && Loader != null && !_detached;
            set => _hasMoreItems = value;
        }

        // The list and a scroll loader can both ask, so a second caller gets the load in flight.
        public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count)
        {
            return IncrementalLoading.Run(_ => LoadMoreItems(count));
        }

        private Task<LoadMoreItemsResult> LoadMoreItems(uint count)
        {
            if (_loading != null)
            {
                return _loading;
            }

            var loading = LoadMoreItemsImpl(count);

            // One that completed inline has already run its finally.
            if (!loading.IsCompleted)
            {
                _loading = loading;
            }

            return loading;
        }

        private async Task<LoadMoreItemsResult> LoadMoreItemsImpl(uint count)
        {
            if (!HasMoreItems)
            {
                return default;
            }

            try
            {
                var result = await Loader.LoadMoreItemsAsync(count);

                _hasMoreItems = result.HasMoreItems;

                // A page filtered away entirely is legitimate, but one that never adds anything
                // while saying there is more would be asked for forever.
                if (result.Count > 0)
                {
                    _emptyLoads = 0;
                }
                else if (_hasMoreItems && ++_emptyLoads >= EmptyLoadLimit)
                {
                    _hasMoreItems = false;
                }

                return new LoadMoreItemsResult { Count = result.Count };
            }
            catch (Exception ex)
            {
                _hasMoreItems = false;
                Logger.Error(ex);
                return default;
            }
            finally
            {
                _loading = null;
            }
        }

        #endregion
    }

    /// <summary>
    /// One group of a <see cref="GroupedItemsView"/>. <see cref="Count"/> is what the view has been
    /// told: a subclass changes what it holds and then reports it through <see cref="Reset"/>,
    /// <see cref="Append"/> or <see cref="NotifyItemsLoaded"/>.
    /// </summary>
    public abstract partial class ItemsGroup : ICollectionViewGroup
    {
        private GroupItemsVector _items;

        internal GroupedItemsView Owner;
        internal int Offset;

        protected ItemsGroup(int count)
        {
            Count = count;
        }

        public int Count { get; internal set; }

        public GroupedItemsView View => Owner;

        /// <summary>
        /// The header's content, and what <c>ScrollIntoView</c> matches a group against.
        /// </summary>
        public virtual object Group => this;

        public IObservableVector<object> GroupItems => _items ??= new GroupItemsVector(this);

        internal object GetItemAt(int index) => GetItem(index);

        internal int IndexOfItemAt(object item) => IndexOfItem(item);

        internal int InRangeTick;

        /// <summary>
        /// Whether the list held the group, or was about to, when the view last looked at its ranges.
        /// </summary>
        public bool IsInRange { get; internal set; }

        internal void Track() => OnTracked();

        internal void Untrack() => OnUntracked();

        internal void NotifyDetached() => OnDetached();

        /// <summary>
        /// The item at an index below <see cref="Count"/>. The list compares items by reference, so
        /// the same index must give the same object until the group is reset, or has left the range.
        /// </summary>
        protected abstract object GetItem(int index);

        /// <summary>
        /// The index of an item this group has handed out, or -1.
        /// </summary>
        protected abstract int IndexOfItem(object item);

        /// <summary>
        /// Called on every tick for each group the list holds or is about to. It
        /// must not change the view before returning, since the view is walking its groups: start
        /// the work and report it when it completes.
        /// </summary>
        protected virtual void OnTracked()
        {
        }

        /// <summary>
        /// Called once for a group that has left the range. The list holds none of its items, so
        /// they can be dropped without telling it. The same rule as <see cref="OnTracked"/> holds.
        /// </summary>
        protected virtual void OnUntracked()
        {
        }

        protected virtual void OnDetached()
        {
        }

        /// <summary>
        /// Called before a reset is reported, when the items handed out so far stop being the
        /// group's.
        /// </summary>
        protected virtual void OnItemsReplaced()
        {
        }

        /// <summary>
        /// Reports that the group now holds <paramref name="count"/> items, any of which may differ
        /// from before. The list rebuilds the group's containers.
        /// </summary>
        protected void Reset(int count)
        {
            OnItemsReplaced();

            if (Owner == null)
            {
                Count = count;
            }
            else
            {
                Owner.OnGroupReset(this, count);
            }
        }

        /// <summary>
        /// Reports items added after the last one, up to <paramref name="count"/>. The containers
        /// already realized are kept.
        /// </summary>
        protected void Append(int count)
        {
            if (count <= Count)
            {
                return;
            }

            if (Owner == null)
            {
                Count = count;
            }
            else
            {
                Owner.OnGroupAppended(this, count);
            }
        }

        /// <summary>
        /// Reports that the items handed out so far have been filled with their data, the objects
        /// and the count unchanged. Only the ones the list holds are drawn again.
        /// </summary>
        protected void NotifyItemsLoaded()
        {
            Owner?.OnGroupItemsLoaded(this);
        }
    }

    /// <summary>
    /// A group whose items are made on first read and kept, which is what the list's reference
    /// comparisons need, until the group is reset. The array is only allocated once
    /// something is read.
    /// </summary>
    public abstract partial class CachedItemsGroup<T> : ItemsGroup where T : class
    {
        private T[] _cache;

        protected CachedItemsGroup(int count)
            : base(count)
        {
        }

        protected abstract T CreateItem(int index);

        protected override object GetItem(int index)
        {
            // Sized lazily, and grown in place by Append, which keeps the items already made.
            if (_cache == null || _cache.Length < Count)
            {
                Array.Resize(ref _cache, Count);
            }

            var item = _cache[index];
            if (item == null)
            {
                _cache[index] = item = CreateItem(index);
            }

            return item;
        }

        /// <summary>
        /// The item already made for an index, or null.
        /// </summary>
        protected T GetCachedItem(int index)
        {
            return _cache != null && index < _cache.Length ? _cache[index] : null;
        }

        protected override int IndexOfItem(object item)
        {
            if (_cache == null || item is not T typed)
            {
                return -1;
            }

            var count = Math.Min(Count, _cache.Length);
            for (int i = 0; i < count; i++)
            {
                if (ReferenceEquals(_cache[i], typed))
                {
                    return i;
                }
            }

            return -1;
        }

        protected override void OnItemsReplaced()
        {
            _cache = null;
        }

        /// <summary>
        /// Drops the items made so far without telling the list. Only for a group out of range.
        /// </summary>
        protected void ReleaseItems()
        {
            _cache = null;
        }
    }

    public sealed partial class VectorChangedArgs : IVectorChangedEventArgs
    {
        public VectorChangedArgs(CollectionChange change, uint index)
        {
            CollectionChange = change;
            Index = index;
        }

        public CollectionChange CollectionChange { get; }

        public uint Index { get; }
    }

    /// <summary>
    /// A read-only vector that XAML reads and never writes. Changes go through the owner, which
    /// raises them itself.
    /// </summary>
    public abstract partial class VirtualVector : IObservableVector<object>
    {
        public event VectorChangedEventHandler<object> VectorChanged;

        internal bool HasListeners => VectorChanged != null;

        internal void Raise(bool detached, CollectionChange change, int index)
        {
            if (detached)
            {
                return;
            }

            // Read once: the shipping compiler loads the field again for the call otherwise.
            var handler = VectorChanged;
            handler?.Invoke(this, new VectorChangedArgs(change, (uint)index));
        }

        public abstract int Count { get; }

        protected abstract object GetAt(int index);

        public abstract int IndexOf(object item);

        public object this[int index]
        {
            get => GetAt(index);
            set => throw new NotSupportedException();
        }

        public bool IsReadOnly => true;

        public bool Contains(object item) => IndexOf(item) >= 0;

        public void CopyTo(object[] array, int arrayIndex)
        {
            var count = Count;
            for (int i = 0; i < count; i++)
            {
                array[arrayIndex + i] = GetAt(i);
            }
        }

        public IEnumerator<object> GetEnumerator()
        {
            var count = Count;
            for (int i = 0; i < count; i++)
            {
                yield return GetAt(i);
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public void Add(object item) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public void Insert(int index, object item) => throw new NotSupportedException();

        public bool Remove(object item) => throw new NotSupportedException();

        public void RemoveAt(int index) => throw new NotSupportedException();
    }

    /// <summary>
    /// A group's items as the panel reads them. It never raises: the panel takes item changes from
    /// the flat view.
    /// </summary>
    public sealed partial class GroupItemsVector : VirtualVector
    {
        private readonly ItemsGroup _group;

        internal GroupItemsVector(ItemsGroup group)
        {
            _group = group;
        }

        public override int Count => _group.Count;

        protected override object GetAt(int index) => _group.GetItemAt(index);

        public override int IndexOf(object item) => _group.IndexOfItemAt(item);
    }

    public sealed partial class GroupsVector : VirtualVector
    {
        private readonly List<ItemsGroup> _groups;

        internal GroupsVector(List<ItemsGroup> groups)
        {
            _groups = groups;
        }

        public override int Count => _groups.Count;

        protected override object GetAt(int index) => _groups[index];

        public override int IndexOf(object item) => item is ItemsGroup group ? _groups.IndexOf(group) : -1;
    }
}
