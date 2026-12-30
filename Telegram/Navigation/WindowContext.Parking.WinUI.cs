//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Telegram.Common;
using Telegram.Host;
using Windows.Graphics;

namespace Telegram.Navigation
{
    public partial class WindowContext
    {
        /// <summary>
        /// Hidden to be shown again rather than closed. It doesn't keep the app running by itself.
        /// </summary>
        internal bool IsParked { get; private set; }

        internal void Park()
        {
            IsParked = true;
            _window.AppWindow.Hide();
            ExitIfIdle();
        }

        /// <summary>
        /// Lays out and renders a parked window where the user can't see it, so that its first
        /// real show has nothing left to load.
        /// </summary>
        internal async void Prepare()
        {
            IsParked = true;
            Win32.SetCloaked(_handle, true);
            _window.AppWindow.Show(false);
            _content?.UpdateLayout();

            await Task.WhenAny(VisualUtilities.WaitForCompositionRenderedAsync(), Task.Delay(500));

            if (IsParked && !_consolidated)
            {
                Park();
                Win32.SetCloaked(_handle, false);
            }
        }

        private void Unpark()
        {
            IsParked = false;
            BackgroundMode.Leave();

            // The monitor it was on may be gone.
            if (DisplayArea.GetFromWindowId(_window.AppWindow.Id, DisplayAreaFallback.None) == null)
            {
                var area = DisplayArea.Primary.WorkArea;
                _window.AppWindow.Move(new PointInt32(area.X, area.Y));
            }

            Win32.SetCloaked(_handle, false);
        }
    }
}
