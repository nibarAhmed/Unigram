//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Settings;
using Microsoft.Win32.SafeHandles;
using Microsoft.Windows.AppLifecycle;
using Telegram.Common;
using Telegram.Host;
using Telegram.Navigation;
using Telegram.Services;
using Windows.ApplicationModel.Activation;
using Windows.Storage;

namespace Telegram
{
    /// <summary>
    /// The entry point the XAML compiler would otherwise generate, taken over for one reason:
    /// <see cref="XamlOptionalChanges"/> has to be set before XAML initialises, and the generated
    /// Main gives no room to do it.
    ///
    /// <c>DXamlCore::InitializeImpl</c> calls <c>XamlOptionalChanges::LockInternal()</c> as its
    /// first statement - their comment calls it "the single choke point for both
    /// Application.Start() and WindowsXamlManager.InitializeForCurrentThread()" - so anything
    /// enabled from the App constructor arrives after the bitmask is locked and is silently
    /// dropped. Hence DISABLE_XAML_GENERATED_MAIN, and hence the body below is the generated one
    /// verbatim apart from the four calls.
    /// </summary>
    public static class Program
    {
        // A running instance answers a redirect on a pool thread, whatever its UI thread is doing,
        // so one that has not answered by now is not going to.
        private static readonly TimeSpan RedirectTimeout = TimeSpan.FromSeconds(10);

        private static DispatcherQueue _dispatcher;

        // Redirected launches the dispatcher has queued and not run yet, and whether the process
        // has decided to end. One lock, so neither can change while the other is read.
        private static readonly object _exitLock = new();
        private static int _pendingLaunches;
        private static bool _exiting;

        // Not set until there is a dispatcher to queue a launch on: the SDK delivers them from the
        // moment Activated is subscribed, well before XAML is up, and one held then goes through as
        // soon as it is. Reset while the process is ending. A launch that arrives then waits on it
        // in OnRedirected and never returns, unless the exit is called off.
        private static readonly ManualResetEventSlim _takingLaunches = new(false);

        // Set while no share window is open or queued, and waited on by every process that
        // redirected a share here. Under _exitLock, with the counts it is set from.
        private static EventWaitHandle _sharesIdle;
        private static int _openShares;

        /// <summary>
        /// What the running instance looked like from here before the user ended it for taking no
        /// launches, or null when this process ended none. Read by App, which reports it once the
        /// crash reporter is up.
        /// </summary>
        public static string EndedInstance { get; private set; }

        /// <summary>
        /// The end of the log file of <see cref="EndedInstance"/>.
        /// </summary>
        public static string EndedInstanceLog { get; private set; }

        [STAThread]
        static void Main(string[] args)
        {
#if CSWINRT3_0
            ComponentActivation.Register();
#else
            WinRT.ComWrappersSupport.InitializeComWrappers();
#endif

            // One instance, which the UWP app model gave the other flavours for free and this one
            // has to ask for: launching a packaged desktop app again simply starts a second
            // process. That second process then opens its own window over a database the first one
            // holds, which is the empty window you get from the Start menu while the tray icon is
            // up. Registering a key here makes every later launch redirect into this process.
            //
            // First, before anything this process would only do for itself.
            var keyInstance = AppInstance.FindOrRegisterForKey("Telegram");

            while (!keyInstance.IsCurrent)
            {
                var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
                if (RedirectActivationTo(activation, keyInstance))
                {
                    if (activation.Data is ShareTargetActivatedEventArgs)
                    {
                        WaitForShares(keyInstance);
                    }

                    GC.KeepAlive(activation);
                    return;
                }

                // The instance that held the key has exited, so it is free - unless another launch
                // took it first, and then this one redirects to that.
                keyInstance = AppInstance.FindOrRegisterForKey("Telegram");
            }

            // Before any window: the updater waits for this process to be gone, then starts the
            // new version itself.
            if (UnpackagedUpdates.TryStartUpdater())
            {
                return;
            }

            keyInstance.Activated += OnRedirected;

            Toast.RegisterApplication();

            EnableOptionalChanges();

            Application.Start(p =>
            {
                _dispatcher = DispatcherQueue.GetForCurrentThread();
                _takingLaunches.Set();

                var context = new DispatcherQueueSynchronizationContext(_dispatcher);
                SynchronizationContext.SetSynchronizationContext(context);

                _ = new App();
                Telegram.VirtualBuffer.VirtualBufferHost.Current.Start(_dispatcher);
            });

            // Every Application.Exit ends up here: Exit on the notification area icon, the last
            // window closing without it, an update. The process exit would otherwise end TDLib in
            // the middle of whatever it was writing.
            Telegram.VirtualBuffer.VirtualBufferHost.Current.Dispose();
            BeginExit(force: true);
            LifetimeService.Current.CloseAll();
        }

        /// <summary>
        /// Stops taking launches, because the process is about to end. False, and nothing changes,
        /// when a redirected launch is still queued and about to open a window, unless
        /// <paramref name="force"/> - which a restart is, as it brings the app back anyway.
        ///
        /// Logged as the caller, and as a warning like everything here: Store builds write nothing
        /// below that to the log file, and a process that gets stuck after this is ended by the
        /// next launch, which has only that file to tell why. See <see cref="EndedInstanceLog"/>.
        /// </summary>
        internal static bool BeginExit(bool force = false, [CallerMemberName] string member = "", [CallerFilePath] string filePath = "", [CallerLineNumber] int line = 0)
        {
            bool exiting;

            lock (_exitLock)
            {
                exiting = _pendingLaunches == 0 || force;

                if (exiting)
                {
                    _exiting = true;
                    _takingLaunches.Reset();
                }
            }

            Logger.Warning(exiting ? "Exiting" : "Not exiting, a launch is queued", member, filePath, line);

            if (exiting)
            {
                // Here rather than once Main is done, which a restart and the end of the session
                // never reach. A crash later in the exit names its own report again.
                WatchDog.Suspend();
            }

            return exiting;
        }

        /// <summary>
        /// True from <see cref="BeginExit"/> on. TDLib is closed or closing by then and the main
        /// window may be destroyed already, so nothing that arrives may activate the app.
        /// </summary>
        internal static bool IsExiting
        {
            get
            {
                lock (_exitLock)
                {
                    return _exiting;
                }
            }
        }

        /// <summary>
        /// The process is not ending after all, so the launches held since
        /// <see cref="BeginExit"/> go through.
        /// </summary>
        internal static void CancelExit()
        {
            lock (_exitLock)
            {
                _exiting = false;
                _takingLaunches.Set();
            }

            Logger.Warning("Not exiting after all");
        }

        /// <summary>
        /// Another launch was handed to this process. It arrives on a background thread. A link or
        /// a share goes through BootStrapper the way the first activation does; anything else only
        /// brings the window back.
        ///
        /// A share is read through the process that redirected it, so this marks the shares busy
        /// before returning, which is what lets that process go: see <see cref="WaitForShares"/>.
        ///
        /// Brought back the way a click on the notification area icon does it, because the window
        /// may be gone: closing to the icon destroys it, and then there is no Main to raise and
        /// no window whose dispatcher could be used, so the UI thread's queue is kept from start.
        ///
        /// A process that is ending cannot take the launch, so this holds it and never returns:
        /// the SDK answers the launching process only once this handler has, and that process
        /// treats this one exiting first as its cue to start in its place - after TDLib has closed,
        /// since that is the last thing this one does.
        /// </summary>
        private static void OnRedirected(object sender, AppActivationArguments args)
        {
            // Outside the lock: Data is a proxy, and every question asked of it is a call into the
            // launching process.
            var activation = args.Data as IActivatedEventArgs;
            var share = activation is ShareTargetActivatedEventArgs;

            if (!share && activation is not IProtocolActivatedEventArgs)
            {
                activation = null;
            }

            while (true)
            {
                if (IsExiting)
                {
                    Logger.Warning("Holding a launch, the process is exiting");
                }

                _takingLaunches.Wait();

                lock (_exitLock)
                {
                    if (_exiting)
                    {
                        continue;
                    }

                    if (_dispatcher.TryEnqueue(() => RunRedirected(activation)))
                    {
                        _pendingLaunches++;

                        if (share)
                        {
                            _sharesIdle ??= new EventWaitHandle(false, EventResetMode.ManualReset, GetSharesIdleName(Environment.ProcessId));
                            _sharesIdle.Reset();
                        }

                        return;
                    }

                    // The dispatcher is gone, so the process is ending whether it said so or not.
                    _exiting = true;
                    _takingLaunches.Reset();
                }
            }
        }

        private static void RunRedirected(IActivatedEventArgs activation)
        {
            try
            {
                lock (_exitLock)
                {
                    _pendingLaunches--;

                    // Only a restart exits with a launch queued, and it brings the app back itself.
                    if (_exiting)
                    {
                        return;
                    }
                }

                Logger.Warning(activation != null ? "Taking a link or a share" : "Taking a launch");

                if (activation != null)
                {
                    BootStrapper.Current.ActivateRedirected(activation);
                }
                else
                {
                    BootStrapper.Current.ActivateFromNotifyIcon();
                }
            }
            finally
            {
                // Only now, with the share's window open and counted: setting it any earlier would
                // let the launching process go between the two.
                lock (_exitLock)
                {
                    UpdateSharesIdle();
                }
            }
        }

        /// <summary>
        /// Every share window counts, including one this process was started with, so a closing
        /// window never needs to know how its share arrived.
        /// </summary>
        internal static void TrackShare(WindowContext window)
        {
            lock (_exitLock)
            {
                _openShares++;
            }

            window.Closed += OnShareClosed;
        }

        private static void OnShareClosed(object sender, EventArgs e)
        {
            ((WindowContext)sender).Closed -= OnShareClosed;

            lock (_exitLock)
            {
                _openShares--;
                UpdateSharesIdle();
            }
        }

        private static void UpdateSharesIdle()
        {
            if (_pendingLaunches == 0 && _openShares == 0)
            {
                _sharesIdle?.Set();
            }
        }

        private static string GetSharesIdleName(int processId)
        {
            return $"Local\\Telegram.SharesIdle.{processId}";
        }

        /// <summary>
        /// The share now runs in the instance it was redirected to, but not without this process:
        /// the SDK hands the arguments over as a COM proxy into it, and the share operation, its
        /// data and the files in it are all read through that proxy. So this process stays until
        /// that instance has no share left open, or has exited.
        /// </summary>
        private static void WaitForShares(AppInstance keyInstance)
        {
            // Missing when the instance never took the share - the user gave up on one that was
            // not responding - and then there is nothing to wait for.
            if (!EventWaitHandle.TryOpenExisting(GetSharesIdleName((int)keyInstance.ProcessId), out var idle))
            {
                return;
            }

            using (idle)
            {
                Process owner;

                try
                {
                    owner = Process.GetProcessById((int)keyInstance.ProcessId);
                }
                catch (ArgumentException)
                {
                    return;
                }

                using (owner)
                using (var exited = new ProcessWaitHandle(owner))
                {
                    WaitHandle.WaitAny([idle, exited]);
                }
            }
        }

        private sealed class ProcessWaitHandle : WaitHandle
        {
            public ProcessWaitHandle(Process process)
            {
                // Not owned: the Process closes it.
                SafeWaitHandle = new SafeWaitHandle(process.Handle, false);
            }
        }

        /// <summary>
        /// True when this process is done: the running instance has the activation, or the user
        /// chose to leave it be. False once that instance has exited, and the key is free to take.
        ///
        /// The redirect runs on a pool thread rather than this one: it is a cross-process COM
        /// call, and blocking the STA that is about to become the UI thread on it deadlocks. There
        /// is no window yet, so there is nothing to pump.
        ///
        /// The SDK's own wait for the running instance has no timeout and does not watch its
        /// process, so one that stops taking requests, or exits before taking this one, would hold
        /// this process there for good. Every later launch would then queue up behind it.
        /// </summary>
        private static bool RedirectActivationTo(AppActivationArguments args, AppInstance keyInstance)
        {
            Process owner;

            try
            {
                // Its PID cannot be reused while keyInstance lives: the SDK holds a handle to it.
                owner = Process.GetProcessById((int)keyInstance.ProcessId);
            }
            catch (ArgumentException)
            {
                return false;
            }

            using (owner)
            {
                var launched = DateTime.Now;

                // The user launched this process, so it may take the foreground and the running
                // one, in the background, may not: its window would only flash on the taskbar.
                // Handed over rather than used here, because the window to raise may not exist
                // until the running process reopens it from the notification area icon.
                Win32.AllowSetForegroundWindow(keyInstance.ProcessId);

                var redirected = Task.Run(async () => await keyInstance.RedirectActivationToAsync(args));
                var exited = owner.WaitForExitAsync();

                switch (Task.WaitAny([redirected, exited], RedirectTimeout))
                {
                    case 0:
                        return true;
                    case 1:
                        return false;
                }

                // While the question is up rather than before it: it can take seconds.
                var instance = Task.Run(() => DescribeInstance(owner, launched));

                // Not through Strings: the language pack is a database the running instance has
                // open, and this process must not touch its data while it lives.
                var text = LocaleFallback.GetString(nameof(Strings.InstanceNotResponding));
                var choice = Win32.MessageBoxW(IntPtr.Zero, text, "Telegram", Win32.MB_YESNO | Win32.MB_ICONWARNING | Win32.MB_SETFOREGROUND);

                // The question can outlive its reason: the instance may have answered meanwhile, or
                // been ended by another launch that asked the same thing.
                if (choice != Win32.IDYES || redirected.IsCompleted)
                {
                    return true;
                }

                if (exited.IsCompleted)
                {
                    return false;
                }

                var description = instance.Result;

                try
                {
                    owner.Kill();
                }
                catch (Exception)
                {
                    // Exited on its own in the meantime, or out of reach. The wait settles which.
                }

                if (owner.WaitForExit(RedirectTimeout))
                {
                    EndedInstance = description;
                    EndedInstanceLog = ReadInstanceLog();
                    return false;
                }

                return true;
            }
        }

        /// <summary>
        /// Tells apart the ways an instance stops taking launches: one that was still starting is
        /// seconds old, one stuck in its exit has no window, and a single thread if it got as far
        /// as ExitProcess, and one with a window that responds believes it is exiting when it is not.
        /// </summary>
        private static string DescribeInstance(Process instance, DateTime launched)
        {
            try
            {
                // The start is in the log's own format, so its lines can be told from those of the
                // sessions before it.
                var started = instance.StartTime;
                var description = string.Format(CultureInfo.InvariantCulture,
                    "The ended instance started at {0:F3}, {1:F1} s before this launch, CPU: {2:F1} s, threads: {3}",
                    (started.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds,
                    (launched - started).TotalSeconds,
                    instance.TotalProcessorTime.TotalSeconds,
                    instance.Threads.Count);

                if (instance.MainWindowHandle == IntPtr.Zero)
                {
                    return description + ", no window";
                }

                // Waits up to five seconds for the window to answer.
                return description + (instance.Responding ? ", window responding" : ", window not responding");
            }
            catch (Exception ex)
            {
                // It may exit at any point in between.
                return "The ended instance could not be read: " + ex.Message;
            }
        }

        /// <summary>
        /// Before this process logs anything of its own, as both write to the same file.
        /// </summary>
        private static string ReadInstanceLog()
        {
            const int MaxLength = 8 * 1024;

            try
            {
                using var stream = new FileStream(Path.Combine(AppPaths.LocalPath, Logger.LogFileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);

                if (stream.Length > MaxLength)
                {
                    stream.Seek(-MaxLength, SeekOrigin.End);
                    reader.ReadLine();
                }

                return reader.ReadToEnd();
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>
        /// All four of them, which is every optional change WinUI 3 2.4 has. Each returns whether
        /// it took, and none is checked: a change this build does not know about is not a reason
        /// to refuse to start, and a locked bitmask would mean the call above moved.
        ///
        /// What they are, in the order they are enabled:
        ///
        /// - DefaultStyleOptimizations swaps the SDK's style set for its *_perf2026.xaml twins,
        ///   which are the same styles with VisualState Setters in place of Storyboards. Worth
        ///   less here than it sounds - about 93% of this app's visual state groups enter an empty
        ///   state at load - so it is an interaction-time win rather than a realization one.
        /// - OptimizeApplyStyles skips applying a style at parse time for an element that is not
        ///   live, and realizes setter values on demand instead of all of them up front. This is
        ///   the one UWP has no equivalent for.
        /// - IconNoGridOptimization parents a FontIcon's TextBlock directly rather than through a
        ///   Grid, which this app realizes a great many of.
        /// - DeferContextFlyoutInit stops every element entering the tree from resolving its
        ///   default ContextFlyout, which for TextBlock and RichTextBlock is a resource-dictionary
        ///   walk per element.
        /// </summary>
        private static void EnableOptionalChanges()
        {
            // An off switch that needs no rebuild: create a file called
            // "xaml-optional-changes.off" in the app's LocalState and relaunch. These four change
            // when styles are applied and what the default ones look like, so they are the first
            // thing to rule out when a control comes up with no template - and ruling them out is
            // otherwise a fifteen minute round trip.
            //
            // Empty turns all four off. Otherwise each line names one to leave off, so a suspect
            // can be confirmed on its own rather than as one of four.
            var disabled = Array.Empty<string>();

            try
            {
                var path = Path.Combine(AppPaths.LocalPath, "xaml-optional-changes.off");
                if (File.Exists(path))
                {
                    disabled = File.ReadAllLines(path)
                        .Select(x => x.Trim())
                        .Where(x => x.Length > 0)
                        .ToArray();

                    if (disabled.Length == 0)
                    {
                        return;
                    }
                }
            }
            catch
            {
                // No identity, or no LocalState yet. Neither is a reason not to start.
            }

            void Enable(XamlChangeId change)
            {
                if (!disabled.Contains(change.ToString(), StringComparer.OrdinalIgnoreCase))
                {
                    XamlOptionalChanges.EnableChange(change);
                }
            }

            Enable(XamlChangeId.DefaultStyleOptimizations);
            Enable(XamlChangeId.OptimizeApplyStyles);
            Enable(XamlChangeId.IconNoGridOptimization);
            Enable(XamlChangeId.DeferContextFlyoutInit);
        }
    }
}
