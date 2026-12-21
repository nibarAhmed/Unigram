using Telegram.VirtualBuffer.Core;
using Xunit;

namespace Telegram.VirtualBuffer.Tests
{
    public sealed class SpeechRoutingAndCoalescingTests
    {
        [Theory]
        [InlineData(VirtualBufferWindowState.Locked, true, false, SpeechRoute.Silent)]
        [InlineData(VirtualBufferWindowState.Locked, false, false, SpeechRoute.Silent)]
        [InlineData(VirtualBufferWindowState.Foreground, true, true, SpeechRoute.Silent)]
        [InlineData(VirtualBufferWindowState.Foreground, true, false, SpeechRoute.Uia)]
        [InlineData(VirtualBufferWindowState.Foreground, false, true, SpeechRoute.Uia)]
        [InlineData(VirtualBufferWindowState.Foreground, false, false, SpeechRoute.Uia)]
        [InlineData(VirtualBufferWindowState.Background, true, true, SpeechRoute.Prism)]
        [InlineData(VirtualBufferWindowState.Background, false, false, SpeechRoute.Prism)]
        public void RouteSpeech_FollowsWindowStateAndMirroredFocus(
            VirtualBufferWindowState windowState,
            bool isHotkeyReply,
            bool focusOnMirroredList,
            SpeechRoute expected)
        {
            Assert.Equal(expected, VirtualBufferRouter.RouteSpeech(windowState, isHotkeyReply, focusOnMirroredList));
        }

        [Theory]
        [InlineData(VirtualBufferSpeechMode.All, true, true, true, false)]
        [InlineData(VirtualBufferSpeechMode.All, false, false, false, true)]
        [InlineData(VirtualBufferSpeechMode.MentionsRepliesAndPrivate, true, true, true, false)]
        [InlineData(VirtualBufferSpeechMode.MentionsRepliesAndPrivate, false, true, false, true)]
        [InlineData(VirtualBufferSpeechMode.MentionsRepliesAndPrivate, false, false, true, true)]
        [InlineData(VirtualBufferSpeechMode.MentionsRepliesAndPrivate, false, false, false, false)]
        [InlineData(VirtualBufferSpeechMode.Muted, false, true, true, false)]
        public void ShouldAnnounceIncoming_RespectsTelegramMuteAndLocalMode(
            VirtualBufferSpeechMode mode,
            bool isChatMuted,
            bool isPrivateChat,
            bool isMentionOrReply,
            bool expected)
        {
            Assert.Equal(expected, VirtualBufferRouter.ShouldAnnounceIncoming(mode, isChatMuted, isPrivateChat, isMentionOrReply));
        }

        [Fact]
        public void Coalescer_DropsStaleInterrupts_AndKeepsTrailingFollowUps()
        {
            var batch = new[]
            {
                SpeechCommand.Speak("chat 1", interrupt: true),
                SpeechCommand.Speak("incoming", interrupt: false),
                SpeechCommand.Speak("chat 2", interrupt: true),
                SpeechCommand.Speak("chat 3", interrupt: true),
                SpeechCommand.Speak("later", interrupt: false),
            };

            var result = SpeechBatchCoalescer.FilterAndCoalesce(batch, locked: false);

            Assert.Equal(
                new[]
                {
                    SpeechCommand.Speak("chat 3", interrupt: true),
                    SpeechCommand.Speak("later", interrupt: false),
                },
                result);
        }

        [Fact]
        public void Coalescer_SilencesEverythingExceptStopWhileLocked()
        {
            var batch = new[]
            {
                SpeechCommand.Speak("a", interrupt: false),
                SpeechCommand.Stop,
                SpeechCommand.Speak("b", interrupt: true),
            };

            Assert.Equal(new[] { SpeechCommand.Stop }, SpeechBatchCoalescer.FilterAndCoalesce(batch, locked: true));
            Assert.Equal(new[] { SpeechCommand.Speak("b", interrupt: true) }, SpeechBatchCoalescer.FilterAndCoalesce(batch, locked: false));
        }

        [Fact]
        public void CycleHelpers_WrapThroughExpectedValues()
        {
            var mode = VirtualBufferSpeechMode.All;
            mode = VirtualBufferRouter.CycleSpeechMode(mode);
            Assert.Equal(VirtualBufferSpeechMode.MentionsRepliesAndPrivate, mode);
            mode = VirtualBufferRouter.CycleSpeechMode(mode);
            Assert.Equal(VirtualBufferSpeechMode.Muted, mode);
            mode = VirtualBufferRouter.CycleSpeechMode(mode);
            Assert.Equal(VirtualBufferSpeechMode.All, mode);

            Assert.Equal(1.5, VirtualBufferRouter.CyclePlaybackSpeed(1.0));
            Assert.Equal(2.0, VirtualBufferRouter.CyclePlaybackSpeed(1.5));
            Assert.Equal(1.0, VirtualBufferRouter.CyclePlaybackSpeed(2.0));
        }
    }
}
