//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Telegram.VirtualBuffer.Core;

namespace Telegram.VirtualBuffer
{
    internal sealed class PrismSpeechEngine : IDisposable
    {
        private readonly BlockingCollection<SpeechCommand> _queue = new();
        private readonly Thread _thread;
        private int _locked;
        private int _reselectPending;
        private int _disposed;
        private GCHandle _selfHandle;

        public PrismSpeechEngine()
        {
            _selfHandle = GCHandle.Alloc(this);
            _thread = new Thread(RunThread)
            {
                Name = "VirtualBufferSpeech",
                IsBackground = true
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        public void SetLocked(bool locked)
        {
            Volatile.Write(ref _locked, locked ? 1 : 0);
            if (locked)
            {
                Stop();
            }
        }

        public void Speak(string text, bool interrupt)
        {
            if (string.IsNullOrWhiteSpace(text) || Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            try
            {
                _queue.Add(SpeechCommand.Speak(text, interrupt));
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void Stop()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            try
            {
                _queue.Add(SpeechCommand.Stop);
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _queue.CompleteAdding();
            if (_thread.IsAlive && Thread.CurrentThread != _thread)
            {
                _thread.Join(TimeSpan.FromSeconds(2));
            }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static unsafe void OnAvailability(IntPtr userdata, ulong backendId, byte* name, byte available)
        {
            if (available == 0 || userdata == IntPtr.Zero)
            {
                return;
            }

            var handle = GCHandle.FromIntPtr(userdata);
            if (handle.Target is PrismSpeechEngine engine)
            {
                Volatile.Write(ref engine._reselectPending, 1);
            }
        }

        private unsafe void RunThread()
        {
            int hr = ComNative.CoInitializeEx(IntPtr.Zero, ComNative.CoinitApartmentThreaded);
            bool comInit = hr >= 0;

            IntPtr ctx = IntPtr.Zero;
            IntPtr backend = IntPtr.Zero;
            string backendName = null;

            try
            {
                try
                {
                    var cfg = PrismNative.ConfigInit();
                    cfg.AvailabilityAutoPowerManage = 0;
                    cfg.AvailabilityCallback = &OnAvailability;
                    cfg.AvailabilityUserdata = GCHandle.ToIntPtr(_selfHandle);
                    ctx = PrismNative.Init(&cfg);
                }
                catch (Exception ex)
                {
                    Logger.Error($"Prism initialization failed: {ex.Message}");
                    ctx = IntPtr.Zero;
                }

                if (ctx == IntPtr.Zero)
                {
                    foreach (var _ in _queue.GetConsumingEnumerable())
                    {
                    }
                    return;
                }

                var batch = new List<SpeechCommand>(8);

                while (!_queue.IsCompleted)
                {
                    SpeechCommand first;
                    try
                    {
                        first = _queue.Take();
                    }
                    catch (InvalidOperationException)
                    {
                        break;
                    }

                    batch.Clear();
                    batch.Add(first);
                    while (_queue.TryTake(out var next))
                    {
                        batch.Add(next);
                    }

                    if (Interlocked.Exchange(ref _reselectPending, 0) != 0)
                    {
                        TryReselectBackend(ctx, ref backend, ref backendName);
                    }

                    bool locked = Volatile.Read(ref _locked) != 0;
                    var commands = SpeechBatchCoalescer.FilterAndCoalesce(batch, locked);
                    foreach (var command in commands)
                    {
                        if (command.IsStop)
                        {
                            if (backend != IntPtr.Zero)
                            {
                                PrismNative.BackendStop(backend);
                            }
                        }
                        else
                        {
                            SpeakInternal(ctx, ref backend, ref backendName, command.Text, command.Interrupt);
                        }
                    }
                }
            }
            finally
            {
                if (backend != IntPtr.Zero)
                {
                    PrismNative.BackendFree(backend);
                }

                if (ctx != IntPtr.Zero)
                {
                    PrismNative.Shutdown(ctx);
                }

                if (_selfHandle.IsAllocated)
                {
                    _selfHandle.Free();
                }

                _queue.Dispose();

                if (comInit)
                {
                    ComNative.CoUninitialize();
                }
            }
        }

        private static unsafe bool EnsureBackend(IntPtr ctx, ref IntPtr backend, ref string backendName)
        {
            if (backend != IntPtr.Zero)
            {
                return true;
            }

            IntPtr candidate = PrismNative.RegistryCreateBest(ctx);
            if (candidate == IntPtr.Zero)
            {
                return false;
            }

            int initErr = PrismNative.BackendInitialize(candidate);
            if (initErr != PrismNative.PrismOk && initErr != PrismNative.PrismErrorAlreadyInitialized)
            {
                PrismNative.BackendFree(candidate);
                return false;
            }

            backend = candidate;
            backendName = ReadUtf8(PrismNative.BackendName(candidate));
            return true;
        }

        private static unsafe void TryReselectBackend(IntPtr ctx, ref IntPtr backend, ref string backendName)
        {
            if (backend == IntPtr.Zero)
            {
                return;
            }

            IntPtr candidate = PrismNative.RegistryCreateBest(ctx);
            if (candidate == IntPtr.Zero)
            {
                return;
            }

            string candidateName = ReadUtf8(PrismNative.BackendName(candidate));
            if (string.Equals(candidateName, backendName, StringComparison.Ordinal))
            {
                PrismNative.BackendFree(candidate);
                return;
            }

            int initErr = PrismNative.BackendInitialize(candidate);
            if (initErr != PrismNative.PrismOk && initErr != PrismNative.PrismErrorAlreadyInitialized)
            {
                PrismNative.BackendFree(candidate);
                return;
            }

            PrismNative.BackendFree(backend);
            backend = candidate;
            backendName = candidateName;
        }

        private static unsafe void SpeakInternal(IntPtr ctx, ref IntPtr backend, ref string backendName, string text, bool interrupt)
        {
            string sanitized = text.Replace('\0', ' ');
            int byteCount = Encoding.UTF8.GetByteCount(sanitized);
            byte[] utf8 = new byte[byteCount + 1];
            Encoding.UTF8.GetBytes(sanitized, 0, sanitized.Length, utf8, 0);
            utf8[byteCount] = 0;

            fixed (byte* ptr = utf8)
            {
                if (!EnsureBackend(ctx, ref backend, ref backendName))
                {
                    return;
                }

                int err = PrismNative.BackendSpeak(backend, ptr, interrupt ? (byte)1 : (byte)0);
                if (err != PrismNative.PrismOk)
                {
                    PrismNative.BackendFree(backend);
                    backend = IntPtr.Zero;
                    backendName = null;

                    if (!EnsureBackend(ctx, ref backend, ref backendName))
                    {
                        return;
                    }

                    err = PrismNative.BackendSpeak(backend, ptr, interrupt ? (byte)1 : (byte)0);
                    if (err != PrismNative.PrismOk)
                    {
                        PrismNative.BackendFree(backend);
                        backend = IntPtr.Zero;
                        backendName = null;
                        return;
                    }
                }

                if (backend != IntPtr.Zero && (PrismNative.BackendGetFeatures(backend) & PrismNative.FeatureSupportsBraille) != 0)
                {
                    PrismNative.BackendBraille(backend, ptr);
                }
            }
        }

        private static unsafe string ReadUtf8(byte* ptr)
        {
            return ptr == null ? null : Marshal.PtrToStringUTF8((IntPtr)ptr);
        }
    }
}
#endif
