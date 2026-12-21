//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Threading.Tasks;
using Telegram.Services;
using Telegram.Td.Api;

namespace Telegram.Common.Recording
{
    public partial class ChatRecordSession
    {
        public void StartVoiceHeadless(IClientService clientService, Chat chat)
        {
            Mode = ChatRecordMode.Voice;
            _viewModel = null;

            LifetimeService.Current.Playback.Pause();
            RequestLock();

            _engine.Start(ChatRecordMode.Voice, chat, (int)clientService.Options.SuggestedVideoNoteLength);
            Update();
        }

        public string CurrentRecordingFilePath => _engine.CurrentFilePath;

        public Task<bool> CompleteHeadlessAsync(IClientService clientService, Chat chat)
        {
            var task = _engine.CompleteHeadlessAsync(clientService, chat);
            _recording = false;
            _locked = false;
            _paused = false;
            Update();
            return task;
        }
    }

    public partial class ChatRecordEngine
    {
        public string CurrentFilePath => _file?.Path;

        public Task<bool> CompleteHeadlessAsync(IClientService clientService, Chat chat)
        {
            var tcs = new TaskCompletionSource<bool>();

            _ = _recordQueue.Enqueue(async () =>
            {
                try
                {
                    var recorder = _recorder;
                    var file = _file;
                    var reader = _reader;

                    if (recorder == null || file == null || chat == null)
                    {
                        tcs.TrySetResult(false);
                        return;
                    }

                    if (recorder.m_mediaCapture != null)
                    {
                        recorder.m_mediaCapture.Failed -= OnFailed;
                    }

                    RecordingStopped?.Invoke(this, EventArgs.Empty);

                    if (reader != null)
                    {
                        try
                        {
                            await reader.StopAsync();
                        }
                        catch
                        {
                        }

                        reader.FrameArrived -= OnAudioFrameArrived;
                        reader.Dispose();
                        QuantumProcessed?.Invoke(0);
                    }

                    var sink = _sink;
                    var waveform = Array.Empty<byte>();
                    TimeSpan duration;

                    if (sink != null)
                    {
                        sink.Complete();
                        duration = sink.Duration;
                        waveform = GetWaveform();
                        sink.Dispose();
                        await recorder.StopAsync();
                    }
                    else
                    {
                        duration = await recorder.StopAsync() ?? TimeSpan.Zero;
                        waveform = GetWaveform();
                    }

                    _recorder = null;
                    _file = null;
                    _reader = null;
                    _sink = null;

                    if (duration.TotalMilliseconds < 700)
                    {
                        try
                        {
                            await file.DeleteAsync();
                        }
                        catch
                        {
                        }

                        RecordingTooShort?.Invoke(this, EventArgs.Empty);
                        tcs.TrySetResult(false);
                        return;
                    }

                    var voice = new InputMessageVoiceNote(
                        new InputVoiceNote(
                            new InputFileLocal(file.Path),
                            Math.Max(1, (int)Math.Round(duration.TotalSeconds)),
                            waveform),
                        null,
                        null);

                    var response = await clientService.SendAsync(new SendMessage(chat.Id, null, null, null, voice));
                    tcs.TrySetResult(response is Message);
                }
                catch
                {
                    _recorder = null;
                    _file = null;
                    _reader = null;
                    _sink = null;
                    tcs.TrySetResult(false);
                }
            });

            return tcs.Task;
        }
    }
}
#endif
