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

        [Fact]
        public void LinkExtractor_HandlesUrlsTextUrlsEmails_DeduplicatesAndSkipsOutOfBounds()
        {
            const string text = "Visit example.com, docs here, mail user@example.com, dup https://example.com, redir example.org/?r=http://x";
            var entities = new[]
            {
                new RawLinkEntity(ExtractedLinkKind.Url, 6, 11, null),
                new RawLinkEntity(ExtractedLinkKind.TextUrl, 19, 9, "https://t.me/unigram"),
                new RawLinkEntity(ExtractedLinkKind.Email, 35, 16, null),
                new RawLinkEntity(ExtractedLinkKind.Url, 57, 19, null), // duplicate of https://example.com
                new RawLinkEntity(ExtractedLinkKind.Url, 84, 23, null), // embedded :// in query string
                new RawLinkEntity(ExtractedLinkKind.Url, 999, 5, null), // out of bounds
            };

            var links = LinkExtractor.Extract(text, entities);

            Assert.Equal(4, links.Count);
            Assert.Equal(new ExtractedLink("example.com", "https://example.com", false), links[0]);
            Assert.Equal(new ExtractedLink("docs here", "https://t.me/unigram", false), links[1]);
            Assert.Equal(new ExtractedLink("user@example.com", "mailto:user@example.com", true), links[2]);
            Assert.Equal(new ExtractedLink("example.org/?r=http://x", "https://example.org/?r=http://x", false), links[3]);
        }
    }
}
