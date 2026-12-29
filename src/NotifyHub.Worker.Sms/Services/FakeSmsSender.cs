using NotifyHub.Worker.Common;

namespace NotifyHub.Worker.Sms.Services;

public sealed class FakeSmsSender(ILogger<FakeSmsSender> logger) : ISmsSender
{
    public async Task SendAsync(string recipient, string body, CancellationToken ct)
    {
        FakeProviderFailure.ThrowIfSimulated(recipient);
        logger.LogInformation("[FAKE] Sending SMS to {Recipient}", recipient);
        await Task.Delay(Random.Shared.Next(100, 500), ct);
        FakeProviderFailure.RecordSuccess(recipient);
        logger.LogInformation("[FAKE] SMS sent successfully to {Recipient}", recipient);
    }
}
