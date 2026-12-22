//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

namespace Telegram.VirtualBuffer.Core
{
    public static class UserActivity
    {
        /// <param name="lastInputTick">GetLastInputInfo's time, or null if it could not be read.</param>
        /// <param name="nowTick">GetTickCount, which wraps every 49.7 days.</param>
        public static bool IsActive(bool isLocked, uint? lastInputTick, uint nowTick, int idleMinutes)
        {
            if (isLocked || lastInputTick is not uint last)
            {
                return false;
            }

            return unchecked(nowTick - last) <= idleMinutes * 60_000L;
        }
    }
}
