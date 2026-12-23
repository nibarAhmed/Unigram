//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Threading.Tasks;
using Telegram.Common.Recording;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Telegram.VirtualBuffer
{
    internal sealed partial class VirtualBufferHost
    {
        private ChatRecordSession _recordSession;
        private bool _recordingPending;
        private MediaPlayer _previewPlayer;
        private bool _previewPlaying;

        private void StartPreviewPlayback()
        {
            string path = _recordSession?.CurrentRecordingFilePath;
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            _previewPlayer ??= new MediaPlayer();
            _previewPlayer.Source = MediaSource.CreateFromUri(new Uri(path));
            _previewPlayer.Play();
            _previewPlaying = true;
        }

        private void StopPreviewPlayer()
        {
            _previewPlaying = false;
            if (_previewPlayer != null)
            {
                _previewPlayer.Pause();
                _previewPlayer.Dispose();
                _previewPlayer = null;
            }
        }

        private async Task HandleRecordPauseResumeAsync()
        {
            if (LifetimeService.Current.Voip.ActiveCall != null)
            {
                Speak(Strings.VirtualBufferRecordingBlockedByCall, isHotkeyReply: true);
                return;
            }

            if (_recordingPending)
            {
                return;
            }

            var session = GetActiveSession();
            if (session == null || _state.SelectedChatId == 0 || !session.ClientService.TryGetChat(_state.SelectedChatId, out Chat chat))
            {
                Speak(Strings.VirtualBufferNoChatSelected, isHotkeyReply: true);
                return;
            }

            if (_recordSession == null || !_recordSession.IsRecording)
            {
                StopPreviewPlayer();
                CleanupRecordSession(cancel: false);

                var recordSession = new ChatRecordSession();
                recordSession.RecordingStarted += OnRecordSessionStarted;
                recordSession.RecordingStopped += OnRecordSessionStopped;
                recordSession.RecordingTooShort += (s, args) => Speak(Strings.VirtualBufferMessageNotSent, isHotkeyReply: true);

                _recordSession = recordSession;
                _recordingPending = true;
                recordSession.RequestLock();
                recordSession.Start(ChatRecordMode.Voice, CreateComposeViewModel(session, chat));
                return;
            }

            StopPreviewPlayer();
            var activeRecord = _recordSession;
            await activeRecord.TogglePauseAsync();
            if (activeRecord == _recordSession)
            {
                Speak(activeRecord.IsPaused ? Strings.VirtualBufferRecordingPaused : Strings.VirtualBufferRecordingResumed, isHotkeyReply: true);
            }
        }

        private void OnRecordSessionStarted(object sender, Windows.Media.Capture.MediaCapture e)
        {
            if (sender != _recordSession)
            {
                return;
            }

            _recordingPending = false;
            Speak(Strings.VirtualBufferRecordingStarted, isHotkeyReply: true);
        }

        private void OnRecordSessionStopped(object sender, EventArgs e)
        {
            if (sender != _recordSession)
            {
                return;
            }

            bool failedToStart = _recordingPending;
            CleanupRecordSession(cancel: false);
            if (failedToStart)
            {
                Speak(Strings.VirtualBufferRecordingFailed, isHotkeyReply: true);
            }
        }

        private void CleanupRecordSession(bool cancel)
        {
            var session = _recordSession;
            _recordSession = null;
            _recordingPending = false;

            if (session != null)
            {
                session.RecordingStarted -= OnRecordSessionStarted;
                session.RecordingStopped -= OnRecordSessionStopped;
                if (cancel)
                {
                    session.Cancel();
                }
            }
        }

        private void HandleSendRecording()
        {
            if (_recordSession == null || !_recordSession.IsRecording)
            {
                Speak(Strings.VirtualBufferNotRecording, isHotkeyReply: true);
                return;
            }

            StopPreviewPlayer();
            var recordSession = _recordSession;
            CleanupRecordSession(cancel: false);
            recordSession.Complete();
        }

        private void HandleDiscardRecording()
        {
            if (_recordSession == null || (!_recordSession.IsRecording && !_recordingPending))
            {
                Speak(Strings.VirtualBufferNotRecording, isHotkeyReply: true);
                return;
            }

            StopPreviewPlayer();
            CleanupRecordSession(cancel: true);
            Speak(Strings.VirtualBufferRecordingDiscarded, isHotkeyReply: true);
        }
    }
}
#endif
