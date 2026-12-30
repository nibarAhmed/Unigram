//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Navigation;
using Telegram.Services;

namespace Telegram.VirtualBuffer
{
    internal sealed partial class VirtualBufferHost
    {
        private const double ComposerWidth = 540;

        // Parked between uses, since building a window takes most of the time it takes to open one.
        private QuickComposerWindow _composer;

        // The composer's pages went with the rest.
        private void OnTrimmed()
        {
            _dispatcher?.TryEnqueue(() =>
            {
                var composer = _composer;
                PrepareComposer();

                // A new one has just been made ready, and a locked one shows the passcode instead.
                if (_composer != composer || LifetimeService.Current.Passcode.IsLockscreenRequired)
                {
                    return;
                }

                if (_active && _activeWindow == null && !Array.Exists(WindowContext.Snapshot(), x => !x.IsParked))
                {
                    _composer?.Rehearse();
                }
            });
        }

        private async void PrepareComposer()
        {
            if (!_active || _activeWindow != null || LifetimeService.Current.Passcode.IsLockscreenRequired || GetActiveSession() is not { } session)
            {
                return;
            }

            try
            {
                if (HasComposerFor(session))
                {
                    return;
                }

                CloseComposer();
                await session.Resolve<IViewService>().OpenAsync(new ViewServiceOptions
                {
                    Width = ComposerWidth,
                    Height = ToolWindowHeight,
                    Content = window => CreateComposer(window, session),
                    IsParked = true
                });
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        private bool HasComposerFor(ISession session)
        {
            return _composer != null && _composer.Session == session && _composer.LanguageId == AppSettings.LanguagePackId;
        }

        private QuickComposerWindow CreateComposer(WindowContext window, ISession session)
        {
            window.Closed += OnComposerClosed;
            return _composer = new QuickComposerWindow(window, session);
        }

        private void OnComposerClosed(object sender, EventArgs e)
        {
            if (_composer?.Window == sender)
            {
                _composer = null;
            }
        }

        private void CloseComposer()
        {
            _composer?.Window.Close();
        }

        private async Task OpenComposerAsync(ISession session, Action<QuickComposerWindow, Action> open)
        {
            if (!HasComposerFor(session))
            {
                CloseComposer();
                await OpenToolWindowAsync(session, string.Empty, ComposerWidth, (window, closed) =>
                {
                    var composer = CreateComposer(window, session);
                    open(composer, closed);
                    return composer;
                });
                return;
            }

            var previousHwnd = _hotkeys?.CaptureCurrentForeground() ?? IntPtr.Zero;
            _activeWindow = Task.FromResult(_composer.Window);
            open(_composer, () => OnToolWindowClosed(previousHwnd));
            _composer.Window.Activate();
        }
    }
}
#endif
