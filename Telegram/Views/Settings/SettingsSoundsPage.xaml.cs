//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.IO;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Windows.Storage.Pickers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsSoundsPage : HostedPage
    {
        private static readonly string[] _fileTypes = { ".mp3", ".wav", ".ogg", ".oga", ".opus", ".flac", ".m4a", ".aac" };

        public SettingsSoundsPage()
        {
            InitializeComponent();
            Transition = PageTransition.Entrance;
            Title = Strings.SoundEffects;

            Add(Messages, SoundEffect.Sent, Strings.SoundEffectSent);
            Add(Messages, SoundEffect.Received, Strings.SoundEffectReceived);
            Add(Messages, SoundEffect.ReceivedOtherChat, Strings.SoundEffectReceivedOther);
            Add(Messages, SoundEffect.Mention, Strings.SoundEffectMention);

            Add(Calls, SoundEffect.VoipIncoming, Strings.SoundEffectIncomingCall);
            Add(Calls, SoundEffect.VoipRingback, Strings.SoundEffectRingback);
            Add(Calls, SoundEffect.VoipConnecting, Strings.SoundEffectConnecting);
            Add(Calls, SoundEffect.VoipBusy, Strings.SoundEffectBusy);
            Add(Calls, SoundEffect.VoipEnd, Strings.SoundEffectCallEnded);
            Add(Calls, SoundEffect.VoipFailed, Strings.SoundEffectCallFailed);
        }

        private void Add(HeaderedControl section, SoundEffect effect, string title)
        {
            var button = new SettingsButton
            {
                Content = title,
                Tag = effect
            };

            button.Click += Sound_Click;
            UpdateDescription(button, effect);

            section.Items.Add(button);
        }

        private static void UpdateDescription(SettingsButton button, SoundEffect effect)
        {
            button.Description = SoundEffects.GetCustomPath(effect) switch
            {
                null => Strings.SoundDefault,
                "" => Strings.NoSound,
                var path => Path.GetFileName(path)
            };
        }

        private void Sound_Click(object sender, RoutedEventArgs e)
        {
            var button = (SettingsButton)sender;
            var effect = (SoundEffect)button.Tag;
            var path = SoundEffects.GetCustomPath(effect);

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(() => path != "", () => Preview(effect), Strings.SoundEffectPlay, Icons.Play);
            flyout.CreateFlyoutItem(() => ChooseFile(button, effect), Strings.SoundEffectChooseFile, Icons.FolderOpen);
            flyout.CreateFlyoutItem(() => path != "", () =>
            {
                SoundEffects.SetNoSound(effect);
                UpdateDescription(button, effect);
            }, Strings.NoSound, Icons.SpeakerOff);
            flyout.CreateFlyoutItem(() => path != null, () =>
            {
                SoundEffects.SetDefault(effect);
                UpdateDescription(button, effect);
                Preview(effect);
            }, Strings.SoundEffectUseDefault, Icons.ArrowReset);

            flyout.ShowAt(button, FlyoutPlacementMode.BottomEdgeAlignedRight);
        }

        private static void Preview(SoundEffect effect)
        {
            SoundEffects.Preview(effect, AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged));
        }

        private async void ChooseFile(SettingsButton button, SoundEffect effect)
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.SuggestedStartLocation = PickerLocationId.MusicLibrary;

                foreach (var type in _fileTypes)
                {
                    picker.FileTypeFilter.Add(type);
                }

                var file = await picker.PickSingleFileAsync(XamlRoot);
                if (file == null)
                {
                    return;
                }

                if (await SoundEffects.SetCustomAsync(effect, file.Path))
                {
                    UpdateDescription(button, effect);
                    Preview(effect);
                }
                else
                {
                    await MessagePopup.ShowAsync(XamlRoot, Strings.SoundEffectInvalidFile, Strings.SoundEffects, Strings.OK);
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }
    }
}
#endif
