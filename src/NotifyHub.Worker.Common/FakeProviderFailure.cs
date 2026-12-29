using System.Collections.Concurrent;

namespace NotifyHub.Worker.Common;

/// <summary>
/// Deterministic failure simulation used only by the fake channel senders.
/// Recipients containing "transient-fail" fail the first attempt and succeed after a retry;
/// recipients containing "permanent-fail" fail every attempt.
/// </summary>
public static class FakeProviderFailure
{
    public const string TransientToken = "transient-fail";
    public const string PermanentToken = "permanent-fail";

    private static readonly ConcurrentDictionary<string, int> TransientAttempts = new(StringComparer.Ordinal);

    public static void ThrowIfSimulated(string recipient)
    {
        if (recipient.Contains(PermanentToken, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Simulated permanent provider failure for '{recipient}'.");

        if (recipient.Contains(TransientToken, StringComparison.OrdinalIgnoreCase))
        {
            var attempt = TransientAttempts.AddOrUpdate(recipient, 1, (_, count) => count + 1);
            if (attempt == 1)
                throw new InvalidOperationException(
                    $"Simulated transient provider failure for '{recipient}' (attempt {attempt}).");
        }
    }

    public static void RecordSuccess(string recipient)
    {
        if (recipient.Contains(TransientToken, StringComparison.OrdinalIgnoreCase))
            TransientAttempts.TryRemove(recipient, out _);
    }
}
