using Rebus.Handlers;
using Rebus.Retry.Simple;
using NotifyHub.Contracts.Messages;
using NotifyHub.Worker.Common;
using NotifyHub.Worker.WhatsApp.Services;

namespace NotifyHub.Worker.WhatsApp.Handlers;

public sealed class SendWhatsAppHandler(
    IWhatsAppSender whatsAppSender,
    NotificationDeliveryProcessor processor)
    : IHandleMessages<SendWhatsAppMessage>, IHandleMessages<IFailed<SendWhatsAppMessage>>
{
    public Task Handle(SendWhatsAppMessage message) =>
        processor.AttemptDeliveryAsync(
            message.NotificationId,
            message.DeliveryId,
            "whatsapp",
            ct => whatsAppSender.SendAsync(message.Recipient, message.Body, ct));

    public Task Handle(IFailed<SendWhatsAppMessage> message) =>
        processor.HandlePermanentFailureAsync(
            message.Message.NotificationId,
            message.Message.DeliveryId,
            "whatsapp",
            message.Exceptions.LastOrDefault()?.Message ?? message.ErrorDescription);
}
