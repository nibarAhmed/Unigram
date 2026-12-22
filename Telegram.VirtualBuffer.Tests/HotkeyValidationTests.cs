using System.Collections.Generic;
using Telegram.VirtualBuffer.Core;
using Xunit;

namespace Telegram.VirtualBuffer.Tests
{
    public sealed class HotkeyValidationTests
    {
        [Fact]
        public void RegisterAll_AppliesNoRepeatOnlyToActionCommands_AndReportsExternalConflicts()
        {
            var recordedFlags = new Dictionary<int, uint>();
            var specs = new[]
            {
                new VirtualBufferHotkeySpec(1, HotkeyValidation.ModControl | HotkeyValidation.ModAlt, 0x26, AllowRepeat: true, "Previous message"),
                new VirtualBufferHotkeySpec(2, HotkeyValidation.ModControl | HotkeyValidation.ModAlt, 0x52, AllowRepeat: false, "Quick reply"),
                new VirtualBufferHotkeySpec(3, HotkeyValidation.ModControl | HotkeyValidation.ModAlt, 0x4F, AllowRepeat: false, "Open link"),
                new VirtualBufferHotkeySpec(4, HotkeyValidation.ModControl, HotkeyValidation.VkInsert, AllowRepeat: false, "Rejected Insert"),
                new VirtualBufferHotkeySpec(5, HotkeyValidation.ModControl, HotkeyValidation.VkCapital, AllowRepeat: false, "Rejected CapsLock"),
            };

            var result = HotkeyValidation.RegisterAll(specs, (id, mods, vk) =>
            {
                if (vk == 0x4F)
                {
                    return false; // Simulate another app owning this chord.
                }

                recordedFlags[id] = mods;
                return true;
            }, startingId: 100);

            Assert.Equal(2, result.RegisteredById.Count);
            Assert.Equal(HotkeyValidation.ModControl | HotkeyValidation.ModAlt, recordedFlags[100]);
            Assert.Equal(HotkeyValidation.ModControl | HotkeyValidation.ModAlt | HotkeyValidation.ModNoRepeat, recordedFlags[101]);

            var conflict = Assert.Single(result.Conflicts);
            Assert.Equal(3, conflict.CommandId);
        }
    }
}
