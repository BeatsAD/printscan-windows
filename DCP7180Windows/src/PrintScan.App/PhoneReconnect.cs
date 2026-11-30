namespace PrintScan.App;

internal sealed class PhoneReconnect(TimeProvider? clock = null)
{
    readonly TimeProvider time = clock ?? TimeProvider.System;
    bool attempting;
    int delaySeconds = 2;
    internal DateTimeOffset? RetryAt { get; private set; }

    internal async Task CheckAsync(Func<Task<bool>> connect, bool wake = false)
    {
        if (attempting || (!wake && RetryAt > time.GetUtcNow())) return;
        attempting = true;
        try
        {
            if (await connect()) Reset();
            else
            {
                RetryAt = time.GetUtcNow().AddSeconds(delaySeconds);
                delaySeconds = Math.Min(delaySeconds * 2, 60);
            }
        }
        finally { attempting = false; }
    }

    internal void Reset() { RetryAt = null; delaySeconds = 2; }
}
