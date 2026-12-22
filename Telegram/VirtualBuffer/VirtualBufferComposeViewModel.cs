//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
using System;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;
using Telegram.ViewModels;

namespace Telegram.VirtualBuffer
{
    internal sealed partial class VirtualBufferComposeViewModel : ComposeViewModel
    {
        public VirtualBufferComposeViewModel(ISession session, Chat chat, MessageTopic topic = null, long replyToMessageId = 0)
            : base(session.ClientService, session.Settings, session.Aggregator)
        {
            Chat = chat;
            TopicId = topic;
            ReplyTo = replyToMessageId != 0
                ? new InputMessageReplyToMessage(replyToMessageId, null, 0, null)
                : null;
        }

        public override Chat Chat { get; set; }

        public override MessageTopic TopicId { get; set; }

        public override MessageTopic OutgoingTopicId => TopicId;

        public InputMessageReplyTo ReplyTo { get; }

        protected override bool CanSchedule => false;

        public event EventHandler MessageSent;

        public event EventHandler SendFailed;

        protected override void ContinueSendMessage(MessageSendOptions options)
        {
            MessageSent?.Invoke(this, EventArgs.Empty);
        }

        protected override async Task<Td.Api.Object> SendMessageAsync(Function function)
        {
            var response = await base.SendMessageAsync(function);
            if (response is Error)
            {
                SendFailed?.Invoke(this, EventArgs.Empty);
            }

            return response;
        }

        protected override async Task<SendPlan> PrepareSendAsync(ComposerSnapshot composer, int messageCount, SchedulingState schedule, bool? silent, bool reorder, long effectId)
        {
            var starCount = PaidMessageHelper.OutgoingStarCount(ClientService, Chat);
            Settings.Chats.TryGet(Chat.Id, null, ChatSetting.PaidMessageStarCount, out long acceptedStarCount);

            if (starCount > 0 && starCount != acceptedStarCount)
            {
                var main = await WindowContext.SwitchToMainAsync();
                if (main?.GetNavigationService() is not { } navigation
                    || !await PaidMessageHelper.ConfirmAsync(navigation, Settings, Chat, messageCount, starCount))
                {
                    return null;
                }
            }

            return new SendPlan
            {
                ReplyTo = composer?.ReplyTo,
                PaidMessageStarCount = starCount,
                DisableNotification = silent ?? false,
                UpdateOrderOfInstalledStickerSets = AppSettings.Stickers.DynamicPackOrder && reorder,
                EffectId = effectId
            };
        }

        protected override ComposerSnapshot PeekComposer()
        {
            return new ComposerSnapshot { ReplyTo = ReplyTo };
        }

        public override FormattedText GetFormattedText(bool clear, bool parseMarkdown)
        {
            return new FormattedText(string.Empty, Array.Empty<TextEntity>());
        }

        protected override void SetFormattedText(FormattedText text)
        {
        }

        public override void ViewSticker(Sticker sticker)
        {
        }

        protected override void HideStickers()
        {
        }
    }
}
#endif
