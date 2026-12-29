namespace NotifyHub.Tests.Integration.Fixtures;

internal static class Polling
{
    public static async Task<T> WaitForAsync<T>(
        Func<Task<T>> probe,
        Func<T, bool> condition,
        TimeSpan timeout,
        string description)
    {
        using var timeoutCts = new CancellationTokenSource(timeout);

        while (true)
        {
            var value = await probe();
            if (condition(value))
                return value;

            if (timeoutCts.IsCancellationRequested)
                throw new TimeoutException($"Timed out after {timeout} waiting for {description}.");

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"Timed out after {timeout} waiting for {description}.");
            }
        }
    }
}
