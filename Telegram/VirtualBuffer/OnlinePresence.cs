//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Telegram.Native;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.VirtualBuffer.Core;

namespace Telegram.VirtualBuffer
{
    internal sealed partial class OnlinePresence : IDisposable
    {
        private readonly GlobalHotkeyManager _hotkeys;
        private readonly DispatcherQueueTimer _timer;

        public OnlinePresence(DispatcherQueue dispatcher, GlobalHotkeyManager hotkeys)
        {
            _hotkeys = hotkeys;
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(15);
            _timer.Tick += OnTick;
            _timer.Start();
        }

        // Set even when unchanged: TDLib ignores a repeated value, and signing in resets it.
        public void Update()
        {
            LifetimeService.Current.ActiveItem.ClientService.Options.Online = IsUserActive();
        }

        private void OnTick(DispatcherQueueTimer sender, object args)
        {
            Update();
        }

        private bool IsUserActive()
        {
            // The input has to be read before the clock, or input in between would look like a wrap.
            uint? lastInput = GetLastInputTick();
            return UserActivity.IsActive(_hotkeys.IsSessionLocked, lastInput, GetTickCount(), AppSettings.VirtualBufferIdleMinutes);
        }

        public void Dispose()
        {
            _timer.Stop();
            _timer.Tick -= OnTick;

            var session = LifetimeService.Current.ActiveItem;
            session.ClientService.Options.Online = WindowContext.Active?.GetNavigationService()?.Session == session;
        }

        private static uint? GetLastInputTick()
        {
            // 0 when it could not be read.
            var time = NativeUtils.GetLastInputTime();
            return time != 0 ? time : null;
        }

        // Not Environment.TickCount, which leaves out time asleep from .NET 11 on.
        [LibraryImport("kernel32.dll")]
        private static partial uint GetTickCount();
    }
}
#endif
