//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Data;

namespace Telegram.Collections
{
    // EventArgs class for the CacheChanged event 
    public class CacheChangedEventArgs<T> : EventArgs
    {
        public T OldItem { get; set; }
        public T NewItem { get; set; }
        public int ItemIndex { get; set; }
    }

    public class ItemCacheRange<T>
    {
        public ItemIndexRange Range { get; }

        public IList<T> Items { get; }

        public ItemCacheRange(int firstIndex, int length, IList<T> items)
        {
            Range = new ItemIndexRange(firstIndex, (uint)length);
            Items = items;
        }
    }

    // Implements a relatively simple cache for items based on a set of ranges
    class ItemCacheManager<T>
    {
        // data structure to hold all the items that are in the ranges the cache manager is looking after
        private List<CacheEntryBlock> _cacheBlocks;

        // List of ranges for items that are not present in the cache
        internal ItemIndexRangeList _requests;
        private bool _requestsStale;

        // The list's ranges sorted and merged, kept as indexes so that taking new ones allocates
        // nothing. The list reports them on every frame it scrolls.
        private int[] _trackedFirst = new int[4];
        private int[] _trackedLast = new int[4];
        private int[] _nextFirst = new int[4];
        private int[] _nextLast = new int[4];
        private int _trackedCount;

        private int _visibleFirst = -1;
        private int _visibleLast = -1;

        // A block on screen is fetched once the visible range has held still this long, and any
        // other once all the ranges have. A list scrolling fast moves its visible range every
        // frame, and the cache window then grows a row per layout pass: waiting on the window
        // would hold back the screen, and not waiting would fetch the window in pieces.
        private static readonly long SettleTicks = Stopwatch.Frequency * 20 / 1000;
        private long _movedAt;
        private long _changedAt;

        // Range of items that is currently being requested
        private ItemIndexRange _requestInProgress;
        // Used to be able to cancel outstanding requests
        private CancellationTokenSource _cancelTokenSource;
        // Callback that will be used to request data
        private fetchDataCallbackHandler _fetchDataCallback;
        // Maximum number of items that can be fetched in one batch
        private int _maxBatchFetchSize;
        // Timer to optimize the the fetching of data so we throttle requests if the list is still changing
        private DispatcherTimer _timer;
        private bool _stopped;

#if DEBUG
        // Name for trace messages, and when debugging so you know which instance of the cache manager you are dealing with
        string _debugName = string.Empty;
#endif
        public ItemCacheManager(fetchDataCallbackHandler callback, int batchsize = 50, string debugName = "ItemCacheManager")
        {
            _cacheBlocks = new List<CacheEntryBlock>();
            _requests = new ItemIndexRangeList();
            _fetchDataCallback = callback;
            _maxBatchFetchSize = batchsize;
            //set up a timer that is used to delay fetching data so that we can catch up if the list is scrolling fast
            _timer = new DispatcherTimer();
            _timer.Tick += OnTimerTick;

#if DEBUG
            _debugName = debugName;
#endif
#if TRACE_DATASOURCE
            Debug.WriteLine(debugName + "* Cache initialized/reset");
#endif
        }

        public event EventHandler<object, CacheChangedEventArgs<T>> CacheChanged;

        public void Stop()
        {
            _stopped = true;
            _cancelTokenSource?.Cancel();
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
        }

        /// <summary>
        /// Indexer for access to the item cache
        /// </summary>
        /// <param name="index">Item Index</param>
        /// <returns></returns>
        public T this[int index]
        {
            get
            {
                // iterates through the cache blocks to find the item
                foreach (CacheEntryBlock block in _cacheBlocks)
                {
                    if (index >= block.FirstIndex && index <= block.LastIndex)
                    {
                        return block[index - block.FirstIndex];
                    }
                }
                return default(T);
            }
            set
            {
                // iterates through the cache blocks to find the right block
                for (int i = 0; i < _cacheBlocks.Count; i++)
                {
                    CacheEntryBlock block = _cacheBlocks[i];
                    if (index >= block.FirstIndex && index <= block.LastIndex)
                    {
                        block[index - block.FirstIndex] = value;
                        return;
                    }
                    // We have moved past the block where the item is supposed to live
                    if (block.FirstIndex > index)
                    {
                        AddOrExtendBlock(index, value, i);
                        return;
                    }
                }

                // No blocks exist, so creating a new block
                AddOrExtendBlock(index, value, _cacheBlocks.Count);
            }
        }

        // Extends an existing block if the item fits at the end, or creates a new block
        private void AddOrExtendBlock(int index, T value, int insertBeforeBlock)
        {
            if (insertBeforeBlock > 0)
            {
                CacheEntryBlock block = _cacheBlocks[insertBeforeBlock - 1];
                if (block.LastIndex == index - 1)
                {
                    block.Append(value);
                    return;
                }
            }

            _cacheBlocks.Insert(insertBeforeBlock, new CacheEntryBlock(index, value));
        }

        /// <summary>
        /// Takes the list's ranges. What they need from the cache is worked out once they have held
        /// still, so a list reporting new ones on every frame costs nothing here.
        /// </summary>
        public void UpdateRanges(ItemIndexRange visibleRange, IReadOnlyList<ItemIndexRange> ranges)
        {
            var changed = SetTrackedRanges(ranges);

            var first = visibleRange.FirstIndex;
            var last = visibleRange.LastIndex;
            var now = Stopwatch.GetTimestamp();

            if (first != _visibleFirst || last != _visibleLast)
            {
                _visibleFirst = first;
                _visibleLast = last;
                _movedAt = now;
            }

            if (changed)
            {
                _requestsStale = true;
                _changedAt = now;
                StartFetchData(SettleTicks);
            }
        }

        // Sorts and merges the ranges into the spare buffers, and swaps them in if they differ.
        private bool SetTrackedRanges(IReadOnlyList<ItemIndexRange> ranges)
        {
            var count = ranges.Count;
            if (count > _nextFirst.Length)
            {
                _nextFirst = new int[count];
                _nextLast = new int[count];
            }

            var sorted = 0;

            for (int i = 0; i < count; i++)
            {
                var range = ranges[i];
                var first = range.FirstIndex;
                var last = range.LastIndex;

                if (first > last)
                {
                    continue;
                }

                // The list reports a handful of ranges, mostly in order already.
                var j = sorted++;
                for (; j > 0 && _nextFirst[j - 1] > first; j--)
                {
                    _nextFirst[j] = _nextFirst[j - 1];
                    _nextLast[j] = _nextLast[j - 1];
                }

                _nextFirst[j] = first;
                _nextLast[j] = last;
            }

            var merged = 0;

            for (int i = 0; i < sorted; i++)
            {
                if (merged > 0 && _nextFirst[i] <= _nextLast[merged - 1] + 1)
                {
                    _nextLast[merged - 1] = Math.Max(_nextLast[merged - 1], _nextLast[i]);
                }
                else
                {
                    _nextFirst[merged] = _nextFirst[i];
                    _nextLast[merged] = _nextLast[i];
                    merged++;
                }
            }

            if (merged == _trackedCount)
            {
                var same = true;

                for (int i = 0; i < merged && same; i++)
                {
                    same = _nextFirst[i] == _trackedFirst[i] && _nextLast[i] == _trackedLast[i];
                }

                if (same)
                {
                    return false;
                }
            }

            var swapFirst = _trackedFirst;
            var swapLast = _trackedLast;

            _trackedFirst = _nextFirst;
            _trackedLast = _nextLast;
            _trackedCount = merged;

            _nextFirst = swapFirst;
            _nextLast = swapLast;
            return true;
        }

        /// <summary>
        /// Whether the list holds the item at <paramref name="index"/>, or is about to.
        /// </summary>
        public bool IsTracked(int index)
        {
            for (int i = 0; i < _trackedCount; i++)
            {
                if (index < _trackedFirst[i])
                {
                    return false;
                }

                if (index <= _trackedLast[i])
                {
                    return true;
                }
            }

            return false;
        }

        // The tracked ranges, less what the cache holds.
        private void UpdateRequests()
        {
            _requestsStale = false;
            _requests.Clear();

            if (_trackedCount == 0)
            {
                return;
            }

            for (int i = 0; i < _trackedCount; i++)
            {
                _requests.Add(new ItemIndexRange(_trackedFirst[i], (uint)(_trackedLast[i] - _trackedFirst[i] + 1)));
            }

            var low = _trackedFirst[0];
            var high = _trackedLast[_trackedCount - 1];

            foreach (CacheEntryBlock cached in _cacheBlocks)
            {
                if (cached.LastIndex >= low && cached.FirstIndex <= high)
                {
                    _requests.Subtract(new ItemIndexRange(cached.FirstIndex, (uint)cached.Count));
                }
            }
        }

        /// <summary>
        /// An index no request spans: a block reaching past it is cut short there, and the rest
        /// stays pending for the next one. 0 when there is none.
        /// </summary>
        public int Seam { get; set; }

        // The block on screen first, then the one nearest to it, so a list that jumps far fills in
        // where it landed and outward from there.
        private ItemIndexRange GetFirstRequestBlock(int maxsize = 50)
        {
            ItemIndexRange nearest = null;
            var distance = int.MaxValue;
            var before = false;

            for (int i = 0; i < _requests.Count; i++)
            {
                var range = _requests[i];

                if (range.LastIndex < _visibleFirst)
                {
                    if (_visibleFirst - range.LastIndex < distance)
                    {
                        nearest = range;
                        distance = _visibleFirst - range.LastIndex;
                        before = true;
                    }

                    continue;
                }

                // The ranges are sorted, so none after this one is nearer.
                if (range.FirstIndex <= _visibleLast || range.FirstIndex - _visibleLast < distance)
                {
                    nearest = range;
                    before = false;
                }

                break;
            }

            if (nearest == null)
            {
                return null;
            }

            int start, end;

            // Above the screen, the end nearest to it.
            if (before)
            {
                end = nearest.LastIndex + 1;
                start = Math.Max(nearest.FirstIndex, end - maxsize);

                if (Seam > start && Seam < end)
                {
                    start = Seam;
                }
            }
            else
            {
                start = Math.Max(nearest.FirstIndex, _visibleFirst);
                end = Math.Min(nearest.LastIndex + 1, start + maxsize);

                if (Seam > start && Seam < end)
                {
                    end = Seam;
                }
            }

            if (start == nearest.FirstIndex && end == nearest.LastIndex + 1)
            {
                return nearest;
            }

            return new ItemIndexRange(start, (uint)(end - start));
        }

        // Never restarted: the tick checks how long the ranges have held still, and comes back for
        // the rest of the wait.
        private void StartFetchData(long delay)
        {
            if (_stopped || _timer.IsEnabled)
            {
                return;
            }

            _timer.Interval = TimeSpan.FromTicks(delay * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
            _timer.Start();
        }

        public delegate Task<ItemCacheRange<T>> fetchDataCallbackHandler(ItemIndexRange range, CancellationToken ct);

        private void OnTimerTick(object sender, object e)
        {
            FetchData();
        }

        private async void FetchData()
        {
            //Stop the timer so we don't get fired again unless data is requested
            _timer.Stop();

            if (_stopped)
            {
                return;
            }

            if (_requestsStale)
            {
                UpdateRequests();
            }

            if (_requestInProgress != null)
            {
                // Verify if an active request is still needed
                if (_requests.Intersects(_requestInProgress))
                {
                    return;
                }
                else
                {
                    // Cancel the existing request
#if TRACE_DATASOURCE
                    Debug.WriteLine(">" + debugName + " Cancelling request: " + requestInProgress.FirstIndex + "->" + requestInProgress.LastIndex);
#endif
                    _cancelTokenSource.Cancel();
                }
            }

            ItemIndexRange nextRequest = GetFirstRequestBlock(_maxBatchFetchSize);

            if (nextRequest != null)
            {
                // Also on the way back from the last request, which would otherwise chain through
                // every block a scrolling list passes.
                var onScreen = nextRequest.FirstIndex <= _visibleLast && nextRequest.LastIndex >= _visibleFirst;
                var held = Stopwatch.GetTimestamp() - (onScreen ? _movedAt : _changedAt);

                if (held < SettleTicks)
                {
                    StartFetchData(SettleTicks - held);
                    return;
                }
            }

            if (nextRequest != null)
            {
                _cancelTokenSource = new CancellationTokenSource();
                CancellationToken ct = _cancelTokenSource.Token;
                _requestInProgress = nextRequest;
                ItemCacheRange<T> data = null;
                try
                {
#if TRACE_DATASOURCE
                    Debug.WriteLine(">" + debugName + " Fetching items " + nextRequest.FirstIndex + "->" + nextRequest.LastIndex);
#endif
                    // Use the callback to get the data, passing in a cancellation token
                    data = await _fetchDataCallback(nextRequest, ct);

                    if (data != null && !ct.IsCancellationRequested)
                    {
#if TRACE_DATASOURCE
                        Debug.WriteLine(">" + debugName + " Inserting items into cache at: " + nextRequest.FirstIndex + "->" + (nextRequest.FirstIndex + data.Length - 1));
#endif
                        for (int i = 0; i < data.Items.Count; i++)
                        {
                            int cacheIndex = (int)(data.Range.FirstIndex + i);

                            T oldItem = this[cacheIndex];
                            T newItem = data.Items[i];

                            // An empty entry is an index the source settled as unfillable. It
                            // goes into a block like any item, because pending requests are
                            // rebuilt from the blocks and it would otherwise be asked for again on
                            // every range change. It never replaces an item already there.
                            if (newItem == null)
                            {
                                if (!IsCached(cacheIndex))
                                {
                                    this[cacheIndex] = default;
                                }

                                continue;
                            }

                            // Nor does another item, which would have the list replace it.
                            if (oldItem == null)
                            {
                                this[cacheIndex] = newItem;

                                // Fire CacheChanged so that the datasource can fire its INCC event, and do other work based on the item having data
                                var handler = CacheChanged;
                                handler?.Invoke(this, new CacheChangedEventArgs<T>() { OldItem = oldItem, NewItem = newItem, ItemIndex = cacheIndex });
                            }
                        }

                        // A short response leaves the rest of the block pending, and the retry
                        // below asks for it from a closer anchor. One that covered none of the
                        // block retires all of it, or a failure would be asked for again forever.
                        var covered = data.Items.Count > 0
                            && data.Range.FirstIndex <= nextRequest.LastIndex
                            && data.Range.LastIndex >= nextRequest.FirstIndex;

                        if (!covered)
                        {
                            _requests.Subtract(nextRequest);
                        }

                        _requests.Subtract(data.Range);
                    }
                }
                // Try/Catch is needed as cancellation is via an exception
                catch (OperationCanceledException) { }
                finally
                {
                    // A request cancelled for a newer one ends after that one has started, and
                    // that one carries on when it is done.
                    if (_requestInProgress == nextRequest)
                    {
                        _requestInProgress = null;
                        FetchData();
                    }
                }
            }
        }


        public bool IsCached(int index)
        {
            foreach (CacheEntryBlock block in _cacheBlocks)
            {
                if (index >= block.FirstIndex && index <= block.LastIndex)
                {
                    return true;
                }
            }

            return false;
        }

        public int FindIndex(Func<T, bool> predicate)
        {
            foreach (CacheEntryBlock entry in _cacheBlocks)
            {
                for (int i = 0; i < entry.Count; i++)
                {
                    if (entry[i] != null && predicate(entry[i]))
                    {
                        return entry.FirstIndex + i;
                    }
                }
            }

            return -1;
        }

        // Sees if the value is in our cache if so it returns the index
        public int IndexOf(T value)
        {
            foreach (CacheEntryBlock entry in _cacheBlocks)
            {
                int index = entry.IndexOf(value);
                if (index != -1) return index + entry.FirstIndex;
            }
            return -1;
        }

        // A run of consecutive items. A batch arrives one item at a time, so it grows by doubling.
        class CacheEntryBlock
        {
            private T[] _items;

            public CacheEntryBlock(int firstIndex, T item)
            {
                _items = new T[4];
                _items[0] = item;
                FirstIndex = firstIndex;
                Count = 1;
            }

            public int FirstIndex { get; }

            public int Count { get; private set; }

            public int LastIndex => FirstIndex + Count - 1;

            public T this[int index]
            {
                get => _items[index];
                set => _items[index] = value;
            }

            public void Append(T item)
            {
                if (Count == _items.Length)
                {
                    Array.Resize(ref _items, Count * 2);
                }

                _items[Count++] = item;
            }

            public int IndexOf(T item)
            {
                return Array.IndexOf(_items, item, 0, Count);
            }
        }
    }
}
