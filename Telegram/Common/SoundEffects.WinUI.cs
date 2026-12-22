//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.IO;
using System.Threading.Tasks;
using Telegram.Native.Media;
using Telegram.Services.Settings;

namespace Telegram.Common
{
    public static partial class SoundEffects
    {
        private const string NoSound = "";

        private static string CustomFolder => Path.Combine(AppPaths.LocalPath, "sounds");

        private static string GetKey(SoundEffect effect) => "SoundEffect" + effect;

        // Null for the default sound, empty for no sound.
        public static string GetCustomPath(SoundEffect effect)
        {
            if (!SettingsStore.Local.TryGet(GetKey(effect), out string value))
            {
                return null;
            }

            if (value == NoSound)
            {
                return NoSound;
            }

            var path = Path.Combine(CustomFolder, value);
            return System.IO.File.Exists(path) ? path : null;
        }

        public static async Task<bool> SetCustomAsync(SoundEffect effect, string source)
        {
            // A folder of its own keeps the file's name for display, and gives a changed file a new
            // path: SoundPlayer caches by path.
            var value = Path.Combine(Guid.NewGuid().ToString("N"), Path.GetFileName(source));
            var path = Path.Combine(CustomFolder, value);

            var copied = await Task.Run(() =>
            {
                if (!SoundPlayer.CanPlay(source))
                {
                    return false;
                }

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    System.IO.File.Copy(source, path);
                    System.IO.File.SetAttributes(path, FileAttributes.Normal);
                    return true;
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                    TryDelete(path);
                    return false;
                }
            });

            if (copied)
            {
                SetValue(effect, value);
            }

            return copied;
        }

        public static void SetNoSound(SoundEffect effect) => SetValue(effect, NoSound);

        public static void SetDefault(SoundEffect effect) => SetValue(effect, null);

        public static void Preview(SoundEffect effect, bool screenReader)
        {
            // Its own category, so that a preview doesn't cut off a call that is ringing.
            if (!TryPlayCustom(effect, 0, SoundCategory.Custom))
            {
                PlayAsset(GetAsset(effect, screenReader).Name, 0, SoundCategory.Custom);
            }
        }

        private static bool TryPlayCustom(SoundEffect effect, int loopCount, SoundCategory category)
        {
            var path = GetCustomPath(effect);
            if (path == null)
            {
                return false;
            }

            if (path != NoSound)
            {
                // The busy tone is one beep played several times; a file is the whole sound.
                SoundPlayer.Play(path, loopCount < 0 ? -1 : 0, category);
            }
            else if (category == SoundCategory.Call)
            {
                // Each call sound silences the one before it, and ringing repeats until then.
                Stop();
            }

            return true;
        }

        private static void SetValue(SoundEffect effect, string value)
        {
            var previous = GetCustomPath(effect);

            if (value == null)
            {
                SettingsStore.Local.Remove(GetKey(effect));
            }
            else
            {
                SettingsStore.Local.SetValue(GetKey(effect), value);
            }

            if (!string.IsNullOrEmpty(previous))
            {
                TryDelete(previous);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                Directory.Delete(Path.GetDirectoryName(path), true);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }
    }
}
#endif
