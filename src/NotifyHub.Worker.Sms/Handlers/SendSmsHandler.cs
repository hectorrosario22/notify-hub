using Rebus.Handlers;
using Rebus.Retry.Simple;
using NotifyHub.Contracts.Messages;
using NotifyHub.Worker.Common;
using NotifyHub.Worker.Sms.Services;

namespace NotifyHub.Worker.Sms.Handlers;

public sealed class SendSmsHandler(
    ISmsSender smsSender,
    NotificationDeliveryProcessor processor)
    : IHandleMessages<SendSmsMessage>, IHandleMessages<IFailed<SendSmsMessage>>
{
    public Task Handle(SendSmsMessage message) =>
        processor.AttemptDeliveryAsync(
            message.NotificationId,
            message.DeliveryId,
            "sms",
            ct => smsSender.SendAsync(message.Recipient, message.Body, ct));

    public Task Handle(IFailed<SendSmsMessage> message) =>
        processor.HandlePermanentFailureAsync(
            message.Message.NotificationId,
            message.Message.DeliveryId,
            "sms",
            message.Exceptions.LastOrDefault()?.Message ?? message.ErrorDescription);
}
