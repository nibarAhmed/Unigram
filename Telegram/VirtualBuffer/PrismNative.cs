//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Telegram.VirtualBuffer
{
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct PrismConfig
    {
        public byte Version;
        public IntPtr Registry;
        public delegate* unmanaged[Cdecl]<IntPtr, ulong, byte*, byte, void> AvailabilityCallback;
        public IntPtr AvailabilityUserdata;
        public uint AvailabilityPollIntervalMs;
        public uint AvailabilityDebounceSamples;
        public uint AvailabilityBackoffMaxMs;
        public byte AvailabilityAutoPowerManage;
        public IntPtr AvailabilityBaselineCallback;
    }

    internal static unsafe partial class PrismNative
    {
        public const int PrismOk = 0;
        public const int PrismErrorAlreadyInitialized = 15;
        public const ulong FeatureSupportsBraille = 1UL << 4;

        [LibraryImport("prism.dll", EntryPoint = "prism_config_init")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial PrismConfig ConfigInit();

        [LibraryImport("prism.dll", EntryPoint = "prism_init")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr Init(PrismConfig* cfg);

        [LibraryImport("prism.dll", EntryPoint = "prism_shutdown")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void Shutdown(IntPtr ctx);

        [LibraryImport("prism.dll", EntryPoint = "prism_registry_create_best")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr RegistryCreateBest(IntPtr ctx);

        [LibraryImport("prism.dll", EntryPoint = "prism_backend_free")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void BackendFree(IntPtr backend);

        [LibraryImport("prism.dll", EntryPoint = "prism_backend_name")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte* BackendName(IntPtr backend);

        [LibraryImport("prism.dll", EntryPoint = "prism_backend_get_features")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial ulong BackendGetFeatures(IntPtr backend);

        [LibraryImport("prism.dll", EntryPoint = "prism_backend_initialize")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial int BackendInitialize(IntPtr backend);

        [LibraryImport("prism.dll", EntryPoint = "prism_backend_speak")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial int BackendSpeak(IntPtr backend, byte* text, byte interrupt);

        [LibraryImport("prism.dll", EntryPoint = "prism_backend_braille")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial int BackendBraille(IntPtr backend, byte* text);

        [LibraryImport("prism.dll", EntryPoint = "prism_backend_stop")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial int BackendStop(IntPtr backend);
    }

    internal static partial class ComNative
    {
        public const uint CoinitApartmentThreaded = 0x2;

        [LibraryImport("ole32.dll")]
        public static partial int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

        [LibraryImport("ole32.dll")]
        public static partial void CoUninitialize();
    }
}
#endif
