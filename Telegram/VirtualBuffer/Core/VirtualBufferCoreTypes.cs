//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

namespace Telegram.VirtualBuffer.Core
{
    public enum VirtualBufferSpeechMode
    {
        All = 0,
        MentionsRepliesAndPrivate = 1,
        Muted = 2,
    }

    public enum VirtualBufferWindowState
    {
        Foreground,
        Background,
        Locked,
    }

    public enum SpeechRoute
    {
        Silent,
        Uia,
        Prism,
    }

    public readonly record struct SpeechCommand(string Text, bool Interrupt, bool IsStop)
    {
        public static SpeechCommand Speak(string text, bool interrupt) => new(text, interrupt, false);

        public static SpeechCommand Stop => new(string.Empty, true, true);

        public bool Interrupts => IsStop || Interrupt;
    }

    public enum VirtualBufferNavStatus
    {
        Moved,
        BoundaryTop,
        BoundaryBottom,
        Empty,
        NeedOlderHistory,
        Unavailable,
    }

    public readonly record struct VirtualBufferNavResult<T>(VirtualBufferNavStatus Status, T Value, int Index, int Count)
    {
        public bool IsAtEnd(int edge, bool hasMore = false)
        {
            return !hasMore && Status switch
            {
                VirtualBufferNavStatus.BoundaryTop or VirtualBufferNavStatus.BoundaryBottom => true,
                VirtualBufferNavStatus.Moved => edge != 0 && Index == (edge < 0 ? 0 : Count - 1),
                _ => false
            };
        }
    }

    public readonly record struct VirtualBufferHotkeySpec(int CommandId, uint Modifiers, uint VirtualKey, bool AllowRepeat, string Label);
}
