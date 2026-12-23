//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Telegram.Common;
using Telegram.Host;
using Telegram.Services;
using Telegram.VirtualBuffer.Core;

namespace Telegram.VirtualBuffer
{
    internal static partial class VirtualBufferWin32
    {
        public const uint WM_HOTKEY = 0x0312;
        public const uint WM_WTSSESSION_CHANGE = 0x02B1;

        public const int WTS_CONSOLE_CONNECT = 0x1;
        public const int WTS_CONSOLE_DISCONNECT = 0x2;
        public const int WTS_REMOTE_CONNECT = 0x3;
        public const int WTS_REMOTE_DISCONNECT = 0x4;
        public const int WTS_SESSION_LOCK = 0x7;
        public const int WTS_SESSION_UNLOCK = 0x8;

        public const uint NOTIFY_FOR_THIS_SESSION = 0;

        public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        public const int WTS_CURRENT_SESSION = -1;
        public const int WTSSessionInfoEx = 25;
        public const int WTS_SESSIONSTATE_LOCK = 0;
        public const int SW_MINIMIZE = 6;

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool UnregisterHotKey(IntPtr hWnd, int id);

        [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        public static partial uint RegisterWindowMessage(string lpString);

        [LibraryImport("user32.dll", EntryPoint = "SetPropW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool SetProp(IntPtr hWnd, string lpString, IntPtr hData);

        [LibraryImport("user32.dll", EntryPoint = "RemovePropW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        public static partial IntPtr RemoveProp(IntPtr hWnd, string lpString);

        [LibraryImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool WTSRegisterSessionNotification(IntPtr hWnd, uint dwFlags);

        [LibraryImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool WTSUnRegisterSessionNotification(IntPtr hWnd);

        [LibraryImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool WTSQuerySessionInformationW(
            IntPtr hServer,
            int sessionId,
            int wtsInfoClass,
            out IntPtr ppBuffer,
            out uint pBytesReturned);

        [LibraryImport("wtsapi32.dll")]
        public static partial void WTSFreeMemory(IntPtr pMemory);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool UnhookWinEvent(IntPtr hWinEventHook);

        [LibraryImport("user32.dll")]
        public static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    }

    internal sealed class GlobalHotkeyManager : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        // These names are shared with the NVDA add-on in Tools/NvdaAddon.
        private const string AddonReadyProperty = "Unigram.VirtualBuffer";
        private const string AddonMessagePrefix = "Unigram.";

        private readonly Dictionary<int, ShortcutCommand> _registered = new();
        private readonly Dictionary<uint, ShortcutCommand> _addonMessages = new();
        private IntPtr _foregroundHook;
        private WinEventProc _foregroundProc;
        private IntPtr _lastExternalForegroundHwnd;
        private bool _wtsRegistered;
        private bool _isLocked;
        private bool _disposed;

        public event Action<ShortcutCommand> HotkeyPressed;
        public event Action<bool> SessionLockChanged;

        public bool IsSessionLocked => _isLocked;

        public void Start()
        {
            HiddenWindow.Create();
            HiddenWindow.MessageReceived += OnHiddenWindowMessage;

            if (HiddenWindow.Handle != IntPtr.Zero && !_wtsRegistered)
            {
                _wtsRegistered = VirtualBufferWin32.WTSRegisterSessionNotification(
                    HiddenWindow.Handle,
                    VirtualBufferWin32.NOTIFY_FOR_THIS_SESSION);
            }

            if (_foregroundHook == IntPtr.Zero)
            {
                _foregroundProc = OnForegroundChanged;
                _foregroundHook = Win32.SetWinEventHook(
                    VirtualBufferWin32.EVENT_SYSTEM_FOREGROUND,
                    VirtualBufferWin32.EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero,
                    Marshal.GetFunctionPointerForDelegate(_foregroundProc),
                    0,
                    0,
                    VirtualBufferWin32.WINEVENT_OUTOFCONTEXT);
            }

            _isLocked = QueryLockState();
            CaptureCurrentForegroundIfExternal();
        }

        private static bool QueryLockState()
        {
            // WTSINFOEX has Level (4 bytes) + 4 bytes alignment padding before WTSINFOEX_LEVEL1
            // (SessionId at +8, SessionState at +12, SessionFlags at +16).
            if (!VirtualBufferWin32.WTSQuerySessionInformationW(
                IntPtr.Zero,
                VirtualBufferWin32.WTS_CURRENT_SESSION,
                VirtualBufferWin32.WTSSessionInfoEx,
                out IntPtr buffer,
                out uint bytesReturned))
            {
                return false;
            }

            try
            {
                if (buffer == IntPtr.Zero || bytesReturned < 20)
                {
                    return false;
                }

                int level = Marshal.ReadInt32(buffer, 0);
                if (level != 1)
                {
                    return false;
                }

                int sessionFlags = Marshal.ReadInt32(buffer, 16);
                return sessionFlags == VirtualBufferWin32.WTS_SESSIONSTATE_LOCK;
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                {
                    VirtualBufferWin32.WTSFreeMemory(buffer);
                }
            }
        }

        public IReadOnlyList<VirtualBufferHotkeySpec> ApplyBindings(IEnumerable<VirtualBufferHotkeySpec> specs)
        {
            UnregisterAll();

            if (HiddenWindow.Handle == IntPtr.Zero || specs == null)
            {
                return Array.Empty<VirtualBufferHotkeySpec>();
            }

            var result = HotkeyValidation.RegisterAll(
                specs,
                (id, mods, vk) => VirtualBufferWin32.RegisterHotKey(HiddenWindow.Handle, id, mods, vk));

            foreach (var pair in result.RegisteredById)
            {
                _registered[pair.Key] = (ShortcutCommand)pair.Value.CommandId;
            }

            return result.Conflicts;
        }

        public void AcceptAddonCommands(IEnumerable<(string Name, ShortcutCommand Command)> commands)
        {
            foreach (var (name, command) in commands)
            {
                var message = VirtualBufferWin32.RegisterWindowMessage(AddonMessagePrefix + name);
                if (message != 0)
                {
                    _addonMessages[message] = command;
                }
            }

            VirtualBufferWin32.SetProp(HiddenWindow.Handle, AddonReadyProperty, 1);
        }

        public void UnregisterAll()
        {
            if (HiddenWindow.Handle != IntPtr.Zero)
            {
                foreach (var id in _registered.Keys)
                {
                    VirtualBufferWin32.UnregisterHotKey(HiddenWindow.Handle, id);
                }
            }

            _registered.Clear();
        }

        public IntPtr CaptureCurrentForeground()
        {
            var hwnd = Win32.GetForegroundWindow();
            return hwnd != IntPtr.Zero ? hwnd : _lastExternalForegroundHwnd;
        }

        public static bool IsCurrentProcessForeground()
        {
            var hwnd = Win32.GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            VirtualBufferWin32.GetWindowThreadProcessId(hwnd, out uint pid);
            return pid == (uint)Environment.ProcessId;
        }

        public static void RestoreForeground(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero && Win32.IsWindowVisible(hwnd))
            {
                Win32.SetForegroundWindow(hwnd);
            }
        }

        public void CaptureCurrentForegroundIfExternal()
        {
            var hwnd = Win32.GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            VirtualBufferWin32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != (uint)Environment.ProcessId)
            {
                _lastExternalForegroundHwnd = hwnd;
            }
        }

        private void OnForegroundChanged(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            VirtualBufferWin32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != (uint)Environment.ProcessId)
            {
                _lastExternalForegroundHwnd = hwnd;
            }
        }

        private void OnHiddenWindowMessage(uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == VirtualBufferWin32.WM_HOTKEY)
            {
                if (_isLocked)
                {
                    return;
                }

                int id = wParam.ToInt32();
                if (_registered.TryGetValue(id, out var hotkey))
                {
                    HotkeyPressed?.Invoke(hotkey);
                }
            }
            else if (_addonMessages.TryGetValue(msg, out var command))
            {
                if (!_isLocked)
                {
                    HotkeyPressed?.Invoke(command);
                }
            }
            else if (msg == VirtualBufferWin32.WM_WTSSESSION_CHANGE)
            {
                int code = wParam.ToInt32();
                bool? nextLocked = code switch
                {
                    VirtualBufferWin32.WTS_SESSION_LOCK => true,
                    VirtualBufferWin32.WTS_CONSOLE_DISCONNECT => true,
                    VirtualBufferWin32.WTS_REMOTE_DISCONNECT => true,
                    VirtualBufferWin32.WTS_SESSION_UNLOCK => false,
                    // A session moved between RDP and the console may never have been locked.
                    VirtualBufferWin32.WTS_CONSOLE_CONNECT => QueryLockState(),
                    VirtualBufferWin32.WTS_REMOTE_CONNECT => QueryLockState(),
                    _ => null
                };

                if (nextLocked.HasValue && nextLocked.Value != _isLocked)
                {
                    _isLocked = nextLocked.Value;
                    SessionLockChanged?.Invoke(_isLocked);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            UnregisterAll();
            VirtualBufferWin32.RemoveProp(HiddenWindow.Handle, AddonReadyProperty);
            HiddenWindow.MessageReceived -= OnHiddenWindowMessage;

            if (_wtsRegistered && HiddenWindow.Handle != IntPtr.Zero)
            {
                VirtualBufferWin32.WTSUnRegisterSessionNotification(HiddenWindow.Handle);
                _wtsRegistered = false;
            }

            if (_foregroundHook != IntPtr.Zero)
            {
                VirtualBufferWin32.UnhookWinEvent(_foregroundHook);
                _foregroundHook = IntPtr.Zero;
            }
        }
    }
}
#endif
