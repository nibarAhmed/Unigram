//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;

namespace Telegram.VirtualBuffer.Core
{
    public readonly record struct HotkeyRegistrationResult(
        IReadOnlyDictionary<int, VirtualBufferHotkeySpec> RegisteredById,
        IReadOnlyList<VirtualBufferHotkeySpec> Conflicts);

    public static class HotkeyValidation
    {
        public const uint ModAlt = 0x0001;
        public const uint ModControl = 0x0002;
        public const uint ModShift = 0x0004;
        public const uint ModWin = 0x0008;
        public const uint ModNoRepeat = 0x4000;

        public const uint VkCapital = 0x14;
        public const uint VkInsert = 0x2D;

        public static bool IsScreenReaderModifierKey(uint virtualKey)
        {
            return virtualKey == VkInsert || virtualKey == VkCapital;
        }

        public static uint EffectiveModifiers(VirtualBufferHotkeySpec spec)
        {
            return spec.AllowRepeat ? spec.Modifiers : (spec.Modifiers | ModNoRepeat);
        }

        public static HotkeyRegistrationResult RegisterAll(
            IEnumerable<VirtualBufferHotkeySpec> specs,
            Func<int, uint, uint, bool> registerHotKey,
            int startingId = 0x5600)
        {
            var registered = new Dictionary<int, VirtualBufferHotkeySpec>();
            var conflicts = new List<VirtualBufferHotkeySpec>();
            var seenChords = new HashSet<(uint Modifiers, uint VirtualKey)>();
            int nextId = startingId;

            foreach (var spec in specs)
            {
                if (spec.VirtualKey == 0 || IsScreenReaderModifierKey(spec.VirtualKey))
                {
                    continue;
                }

                var chord = (spec.Modifiers, spec.VirtualKey);
                if (!seenChords.Add(chord))
                {
                    conflicts.Add(spec);
                    continue;
                }

                int id = nextId++;
                uint flags = EffectiveModifiers(spec);
                if (registerHotKey(id, flags, spec.VirtualKey))
                {
                    registered[id] = spec;
                }
                else
                {
                    conflicts.Add(spec);
                }
            }

            return new HotkeyRegistrationResult(registered, conflicts);
        }
    }
}
