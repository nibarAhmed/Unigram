//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Native.Media;
using Telegram.Td.Api;

namespace Telegram.Common
{
    public static partial class SoundEffects
    {
        private static string _assets;

        private static bool _suspended;

        public static void Suspend()
        {
            _suspended = true;
            Stop();
        }

        public static void Resume()
        {
            _suspended = false;
        }

        public static void Stop()
        {
            SoundPlayer.StopAll();
        }

        public static void Play(SoundEffect effect, bool screenReader = true)
        {
            if (_suspended)
            {
                return;
            }

            var (name, loopCount, category) = GetAsset(effect, screenReader);

#if WINUI3
            if (TryPlayCustom(effect, loopCount, category))
            {
                return;
            }
#endif

            PlayAsset(name, loopCount, category);
        }

        private static (string Name, int LoopCount, SoundCategory Category) GetAsset(SoundEffect effect, bool screenReader)
        {
            return effect switch
            {
                SoundEffect.Sent => ("sent.mp3", 0, SoundCategory.Notification),
                SoundEffect.Received => (screenReader ? "received.mp3" : "sent.mp3", 0, SoundCategory.Notification),
                SoundEffect.ReceivedOtherChat => ("received_other.mp3", 0, SoundCategory.Notification),
                SoundEffect.Mention => ("mention.mp3", 0, SoundCategory.Notification),
                SoundEffect.VoipIncoming => ("voip_incoming.mp3", -1, SoundCategory.Call),
                SoundEffect.VoipRingback => ("voip_ringback.mp3", -1, SoundCategory.Call),
                SoundEffect.VoipConnecting => ("voip_connecting.mp3", 0, SoundCategory.Call),
                SoundEffect.VoipBusy => ("voip_busy.mp3", 4, SoundCategory.Call),
                SoundEffect.VoipEnd => ("voip_end.mp3", 0, SoundCategory.Call),
                SoundEffect.VoipFailed => ("voip_failed.mp3", 0, SoundCategory.Call),
                SoundEffect.VideoChatJoin => ("voicechat_join.mp3", 0, SoundCategory.VideoChat),
                SoundEffect.VideoChatLeave => ("voicechat_leave.mp3", 0, SoundCategory.VideoChat),
                _ => throw new ArgumentOutOfRangeException(nameof(effect))
            };
        }

        public static void Play(File file)
        {
            if (file.Local.IsDownloadingCompleted && !_suspended)
            {
                SoundPlayer.Play(file.Local.Path, 0, SoundCategory.Custom);
            }
        }

        private static void PlayAsset(string name, int loopCount, SoundCategory category)
        {
            _assets ??= System.IO.Path.Combine(AppPaths.InstalledPath, "Assets", "Audio");
            SoundPlayer.Play(System.IO.Path.Combine(_assets, name), loopCount, category);
        }
    }

    public enum SoundEffect
    {
        Sent,
        Received,
        VoipIncoming,
        VoipRingback,
        VoipBusy,
        VoipFailed,
        VoipEnd,
        VoipConnecting,
        VideoChatJoin,
        VideoChatLeave,
        ReceivedOtherChat,
        Mention
    }
}
