//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;

namespace Telegram.VirtualBuffer.Core
{
    public static class SpeechBatchCoalescer
    {
        public static List<SpeechCommand> FilterAndCoalesce(IReadOnlyList<SpeechCommand> batch, bool locked)
        {
            var filtered = new List<SpeechCommand>(batch.Count);

            for (int i = 0; i < batch.Count; i++)
            {
                var command = batch[i];
                if (locked && !command.IsStop)
                {
                    continue;
                }

                filtered.Add(command);
            }

            int lastInterrupt = -1;
            for (int i = filtered.Count - 1; i >= 0; i--)
            {
                if (filtered[i].Interrupts)
                {
                    lastInterrupt = i;
                    break;
                }
            }

            if (lastInterrupt > 0)
            {
                filtered.RemoveRange(0, lastInterrupt);
            }

            return filtered;
        }
    }
}
